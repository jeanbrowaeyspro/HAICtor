using System.Text;
using System.Text.Json;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Json;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Vibe;

/// <summary>
/// Conversation avec Mistral Vibe par ACP, sans fenêtre : ouverture ou reprise de la session, messages (pièces jointes
/// comprises), arrêt du tour, demandes d'autorisation, réglages (mode, modèle, réflexion) et quota du forfait.
/// Tout ce qui arrive de l'agent passe par <c>post</c> (fil de l'interface) avant de toucher l'état.
/// </summary>
public sealed class VibeAgent : IChatAgent
{
    /// <summary>Identifiant du réglage du modèle dans Vibe.</summary>
    public const string ModelConfigId = "model";

    /// <summary>Identifiant du réglage de la réflexion dans Vibe.</summary>
    public const string ThinkingConfigId = "thinking";

    /// <summary>Méthode de connexion par le navigateur annoncée par Vibe.</summary>
    public const string BrowserAuth = "browser-auth";

    private AcpClient _client;
    private readonly string _workingDirectory;
    private readonly Action<Action> _post;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _turns = new(1, 1);
    private readonly SemaphoreSlim _suggestions = new(1, 1);
    private readonly Dictionary<string, (string Tool, string Input)> _toolCalls = [];
    private readonly Dictionary<string, PendingPermission> _permissions = [];
    private StringBuilder? _quietReply;
    /// <summary>
    /// Réglages choisis pendant un tour (ou pendant l'envoi d'un autre réglage) : gardés, envoyés à la pause suivante,
    /// avant que le tour ne soit libéré. Verrouillé : rempli depuis le fil appelant, vidé par le tour.
    /// </summary>
    private readonly Dictionary<string, string> _optionsAtNextPause = [];
    private bool _disposed;

    /// <param name="post">Exécute l'action sur le fil de l'interface ; directe dans les tests.</param>
    /// <param name="imageDirectory">Dossier où enregistrer les images reçues pour les afficher dans le fil.</param>
    public VibeAgent(AcpClient client, string workingDirectory, Action<Action> post, TimeProvider? clock = null, string? imageDirectory = null)
    {
        _workingDirectory = workingDirectory;
        _post = post;
        _clock = clock ?? TimeProvider.System;
        Transcript = new AcpTranscript(_clock, imageDirectory);
        _client = Attach(client);
    }

    /// <summary>Fil de la conversation converti en entrées du chat, avec jetons, titre et commandes.</summary>
    public AcpTranscript Transcript { get; }

    AgentTranscript IChatAgent.Transcript => Transcript;

    /// <summary>Identifiant de la session Vibe, connu après <see cref="OpenAsync"/>.</summary>
    public string? SessionId { get; private set; }

    /// <summary>Réglages de la session tels que Vibe les applique.</summary>
    public IReadOnlyList<AcpOption> Options { get; private set; } = [];

    /// <summary>Tour en cours (message envoyé, réponse pas finie).</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Demandes d'autorisation qui attendent une réponse, au format des cartes du chat.</summary>
    public IReadOnlyList<RelayPermission> Permissions => _permissions.Values.Select(p => p.Request).ToList();

    /// <summary>Dernier quota du forfait Vibe lu, null tant qu'il n'est pas connu ou s'il ne se lit plus.</summary>
    public VibePlanUsage? PlanUsage { get; private set; }

    /// <summary>Entrées prêtes dans <see cref="Transcript"/>, tour commencé ou fini, demande d'autorisation arrivée ou partie.</summary>
    public event EventHandler? Changed;

    /// <summary>Réglages changés par Vibe (réponse à un changement, notification).</summary>
    public event EventHandler? OptionsChanged;

    /// <summary>
    /// Initialise l'agent puis reprend la session <paramref name="sessionId"/> (son historique est rejoué) ou en ouvre une
    /// nouvelle. Compte non connecté : <see cref="RpcException"/> de code <see cref="AcpClient.AuthRequiredCode"/>.
    /// </summary>
    public async Task OpenAsync(string? sessionId, string clientVersion)
    {
        await _client.InitializeAsync("HAICtor", clientVersion);
        var session = sessionId is null
            ? await _client.NewSessionAsync(_workingDirectory)
            : await _client.LoadSessionAsync(sessionId, _workingDirectory);
        // Attendu : l'appelant lit SessionId (et le fil rejoué, posté avant) dès le retour, pour l'enregistrer.
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            try
            {
                SessionId = session.SessionId;
                SetOptions(session.Options);
                Publish();
            }
            finally
            {
                applied.TrySetResult();
            }
        });
        await applied.Task;
    }

    /// <summary>
    /// Reprend la session sur un nouveau vibe-acp (l'ancien est arrêté) : le fil est vidé, puis rejoué par Vibe avec ce
    /// qui a été fait entre-temps hors de HAICtor.
    /// </summary>
    public Task ReopenAsync(AcpClient client, string clientVersion)
    {
        DropPermissions();
        _toolCalls.Clear();
        _quietReply = null;
        IsRunning = false;
        Transcript.Reset();
        _client = Attach(client);
        return OpenAsync(SessionId, clientVersion);
    }

    private AcpClient Attach(AcpClient client)
    {
        client.SessionUpdate += (sessionId, parameters) => _post(() => OnSessionUpdate(sessionId, parameters));
        client.PermissionHandler = OnPermissionAsync;
        client.Transcription += (text, error) => _post(() =>
        {
            if (error is not null)
                TranscriptionFailed?.Invoke(error);
            else if (text is not null)
                TranscriptionDelta?.Invoke(text);
        });
        return client;
    }

    public event Action<string>? TranscriptionDelta;

    public event Action<string>? TranscriptionFailed;

    public Task<string?> StartTranscriptionAsync() => _client.VoiceAsync("transcribeStart");

    /// <summary>Rend la main après les morceaux de texte déjà reçus, postés avant sur le même fil.</summary>
    public async Task<string?> StopTranscriptionAsync()
    {
        var error = await _client.VoiceAsync("transcribeStop");
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() => applied.TrySetResult());
        await applied.Task;
        return error;
    }

    public Task CancelTranscriptionAsync() => _client.VoiceAsync("transcribeCancel");

    /// <summary>Connexion au compte Mistral par le navigateur, puis ouverture comme <see cref="OpenAsync"/>.</summary>
    public async Task LoginAsync()
    {
        var method = _client.AuthMethods.Contains(BrowserAuth) ? BrowserAuth : _client.AuthMethods.FirstOrDefault() ?? BrowserAuth;
        await _client.AuthenticateAsync(method);
    }

    /// <summary>
    /// Message du chat (texte et pièces jointes de <see cref="ChatMessage.Compose"/>) : affiché dans le fil, puis envoyé
    /// quand le tour précédent est fini. Rend la raison de fin du tour.
    /// </summary>
    public async Task<string?> PromptAsync(string message)
    {
        _post(() => Transcript.AddPrompt(message));
        return await RunTurnAsync(Parts(message), quiet: false);
    }

    /// <summary>Commande validée sans apparaître dans le fil ; rend le texte de la réponse.</summary>
    public async Task<string> QuietCommandAsync(string command)
    {
        var reply = new StringBuilder();
        await RunTurnAsync([new AcpTextPart(command)], quiet: true, reply);
        return reply.ToString();
    }

    /// <summary>Quota du forfait lu par /usage (sans appel au modèle) ; null si la réponse ne se lit pas.</summary>
    public async Task<VibePlanUsage?> RefreshPlanUsageAsync()
    {
        var usage = VibePlanUsage.TryParse(await QuietCommandAsync(VibePlanUsage.Command));
        _post(() => PlanUsage = usage);
        return usage;
    }

    /// <summary>
    /// Suggestion calculée dans une session temporaire, avec le plus petit modèle du catalogue de HAICtor.
    /// La session courante, son modèle et son fil ne sont pas modifiés. La session temporaire est toujours supprimée.
    /// </summary>
    public async Task<string?> SuggestAsync(string request, CancellationToken cancellation = default)
    {
        if (_disposed || SessionId is null)
            return null;
        await _suggestions.WaitAsync(cancellation);
        try
        {
            if (_disposed)
                return null;
            if (ModelCatalog.SmallestMistral() is not { } smallest)
                return null;
            var client = _client;
            var session = await client.NewSessionAsync(_workingDirectory, cancellation);
            var id = session.SessionId;
            try
            {
                if (session.Option(ModelConfigId) is not { } model
                    || model.Choices.All(choice => choice.Value != smallest))
                    return null;
                if (model.Current != smallest)
                    await client.SetOptionAsync(id, ModelConfigId, smallest, cancellation);
                var reply = new StringBuilder();
                Action<string, JsonElement> onUpdate = (updatedId, parameters) =>
                {
                    if (updatedId != id)
                        return;
                    var update = parameters.TryGetProperty("update", out var u) ? u : parameters;
                    if (JsonText.Text(update, "sessionUpdate") == "agent_message_chunk"
                        && update.TryGetProperty("content", out var content))
                        reply.Append(JsonText.Text(content, "text"));
                };
                string? stop = null;
                client.SessionUpdate += onUpdate;
                try
                {
                    stop = await client.PromptAsync(id, [new AcpTextPart(request)], cancellation);
                }
                finally
                {
                    client.SessionUpdate -= onUpdate;
                }
                return stop == "end_turn" ? reply.ToString().Trim() : null;
            }
            finally
            {
                await client.DeleteSessionAsync(id, CancellationToken.None);
            }
        }
        finally
        {
            _suggestions.Release();
        }
    }

    /// <summary>Arrête le tour : les demandes d'autorisation en attente sont annulées.</summary>
    public async Task CancelAsync()
    {
        if (SessionId is not { } id)
            return;
        DropPermissions();
        await _client.CancelAsync(id);
        Publish();
    }

    /// <summary>Réponse du chat à une demande d'autorisation.</summary>
    public void Answer(RelayPermission request, PermissionChoice choice)
    {
        if (!_permissions.Remove(request.Id, out var pending))
            return;
        pending.Answer.TrySetResult(VibePermissions.OptionFor(choice, pending.Options));
        Publish();
    }

    void IChatAgent.Answer(RelayPermission request, PermissionAnswer answer) => Answer(request, answer.Choice);

    /// <summary>
    /// Change un réglage ; seule la réponse de Vibe fait foi (une notification contraire peut la précéder).
    /// Tour en cours (message, commande silencieuse ou autre réglage) : rien n'est envoyé pendant le travail, le choix
    /// est gardé (le dernier l'emporte, un retour à la valeur en vigueur annule un choix en attente) et part à la pause
    /// suivante, avant que le tour suivant ne commence.
    /// </summary>
    public async Task SetOptionAsync(string configId, string value)
    {
        if (SessionId is not { } id)
            return;
        if (!await _turns.WaitAsync(0))
        {
            lock (_optionsAtNextPause)
                _optionsAtNextPause[configId] = value;
            return;
        }
        try
        {
            lock (_optionsAtNextPause)
                _optionsAtNextPause.Remove(configId);
            var options = await _client.SetOptionAsync(id, configId, value);
            _post(() => SetOptions(options));
        }
        finally
        {
            await ReleaseTurnAsync(id);
        }
    }

    /// <summary>Un choix de ce réglage attend la pause suivante.</summary>
    public bool IsPending(string configId)
    {
        lock (_optionsAtNextPause)
            return _optionsAtNextPause.ContainsKey(configId);
    }

    /// <summary>
    /// Tour libéré après l'envoi des réglages gardés pendant qu'il était pris ; repris aussitôt si un réglage est arrivé
    /// entre l'envoi et la libération.
    /// </summary>
    private async Task ReleaseTurnAsync(string id)
    {
        while (true)
        {
            try
            {
                await ApplyOptionsAtNextPauseAsync(id);
            }
            finally
            {
                _turns.Release();
            }
            if (_disposed || !HasOptionsAtNextPause || !await _turns.WaitAsync(0))
                return;
        }
    }

    private bool HasOptionsAtNextPause
    {
        get
        {
            lock (_optionsAtNextPause)
                return _optionsAtNextPause.Count > 0;
        }
    }

    /// <summary>
    /// Réglages gardés, envoyés le modèle d'abord (la réflexion en dépend) ; un réglage déjà en vigueur (retour à la
    /// valeur d'avant pendant le tour) n'est pas envoyé. Un échec ne remonte pas.
    /// </summary>
    private async Task ApplyOptionsAtNextPauseAsync(string id)
    {
        while (!_disposed && TakeOptionAtNextPause() is var (configId, value))
        {
            if (Options.FirstOrDefault(option => option.Id == configId)?.Current == value)
                continue;
            try
            {
                var options = await _client.SetOptionAsync(id, configId, value);
                _post(() => SetOptions(options));
            }
            catch (Exception exception) when (exception is RpcException or IOException or ObjectDisposedException
                                                  or InvalidOperationException)
            {
                Log.Info($"Réglage choisi pendant le tour non appliqué ({configId} : {exception.Message})");
            }
        }
    }

    /// <summary>Prochain réglage gardé, le modèle d'abord ; null s'il n'en reste pas.</summary>
    private (string ConfigId, string Value)? TakeOptionAtNextPause()
    {
        lock (_optionsAtNextPause)
        {
            if (_optionsAtNextPause.Count == 0)
                return null;
            var configId = _optionsAtNextPause.ContainsKey(ModelConfigId) ? ModelConfigId : _optionsAtNextPause.Keys.First();
            _optionsAtNextPause.Remove(configId, out var value);
            return (configId, value!);
        }
    }

    private async Task<string?> RunTurnAsync(IEnumerable<AcpPromptPart> parts, bool quiet, StringBuilder? reply = null)
    {
        await _turns.WaitAsync();
        try
        {
            if (SessionId is not { } id)
                return null;
            _post(() =>
            {
                _quietReply = quiet ? reply : null;
                if (!quiet)
                {
                    IsRunning = true;
                    Transcript.BeginTurn();
                    Publish();
                }
            });
            try
            {
                return await _client.PromptAsync(id, parts);
            }
            finally
            {
                _post(() =>
                {
                    _quietReply = null;
                    if (!quiet)
                    {
                        IsRunning = false;
                        Transcript.Flush();
                        Publish();
                    }
                });
            }
        }
        finally
        {
            // Pause : les réglages choisis pendant le tour partent avant le message suivant ou la commande silencieuse.
            if (SessionId is { } id)
                await ReleaseTurnAsync(id);
            else
                _turns.Release();
        }
    }

    private void OnSessionUpdate(string sessionId, JsonElement parameters)
    {
        if (_disposed || (SessionId is not null && sessionId != SessionId))
            return;
        var update = parameters.TryGetProperty("update", out var u) ? u : parameters;
        var kind = JsonText.Text(update, "sessionUpdate");
        if (_quietReply is { } reply)
        {
            if (kind == "agent_message_chunk" && update.TryGetProperty("content", out var content))
                reply.Append(JsonText.Text(content, "text"));
            return;
        }
        if (kind == "tool_call" && JsonText.Text(update, "toolCallId") is { } toolCallId)
            _toolCalls[toolCallId] = AcpTranscript.ClaudeTool(update);
        if (kind == "config_option_update")
            return;
        Transcript.Apply(parameters);
        Publish();
    }

    private Task<string?> OnPermissionAsync(AcpPermissionRequest request)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            // Session temporaire d'une suggestion (SuggestAsync) : aucun outil, la demande est refusée sans carte.
            if (_disposed || (SessionId is not null && request.SessionId != SessionId))
            {
                answer.TrySetResult(null);
                return;
            }
            var (tool, input) = _toolCalls.GetValueOrDefault(request.ToolCallId, ("Tool", "{}"));
            var canAlways = request.Options.Any(option => option.Kind == "allow_always");
            var relay = new RelayPermission(request.ToolCallId, _clock.GetLocalNow(), 0, tool, null, input, canAlways ? "[]" : null);
            _permissions[request.ToolCallId] = new PendingPermission(relay, request.Options, answer);
            Publish();
        });
        return answer.Task;
    }

    private void SetOptions(IReadOnlyList<AcpOption> options)
    {
        Options = options;
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Publish() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Texte du message, puis images en base64 et fichiers texte joints (ressource avec leur contenu).</summary>
    internal static IReadOnlyList<AcpPromptPart> Parts(string message)
    {
        var (text, paths) = ChatMessage.Parse(message);
        List<AcpPromptPart> parts = [new AcpTextPart(text)];
        foreach (var path in paths.Where(File.Exists))
        {
            if (new ChatAttachment(path).IsImage)
                parts.Add(new AcpImagePart(ImageMime(path), File.ReadAllBytes(path)));
            else
                parts.Add(new AcpFilePart(path, File.ReadAllText(path)));
        }
        return parts;
    }

    private static string ImageMime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        _ => "image/png",
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DropPermissions();
        _client.Dispose();
    }

    /// <summary>Demandes d'autorisation en attente annulées : Vibe ne reçoit aucun choix.</summary>
    private void DropPermissions()
    {
        foreach (var pending in _permissions.Values)
            pending.Answer.TrySetResult(null);
        _permissions.Clear();
    }

    private sealed record PendingPermission(RelayPermission Request, IReadOnlyList<AcpPermissionOption> Options, TaskCompletionSource<string?> Answer);
}

/// <summary>Choix des cartes d'autorisation du chat vers les options de Vibe.</summary>
public static class VibePermissions
{
    /// <summary>Option de Vibe pour <paramref name="choice"/> : identifiant connu, sinon le premier choix de même nature.</summary>
    public static string? OptionFor(PermissionChoice choice, IReadOnlyList<AcpPermissionOption> options)
    {
        var (id, kind) = choice switch
        {
            PermissionChoice.Allow => ("allow_once", "allow_once"),
            PermissionChoice.AllowSession => ("allow_always", "allow_always"),
            PermissionChoice.AllowAlways => ("allow_always_permanent", "allow_always"),
            _ => ("reject_once", "reject_once"),
        };
        return (options.FirstOrDefault(option => option.OptionId == id)
                ?? options.FirstOrDefault(option => option.Kind == kind))?.OptionId;
    }
}
