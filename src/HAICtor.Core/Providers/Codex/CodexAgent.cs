using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Json;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Codex;

/// <summary>
/// Session Codex menée par codex app-server : tours, demandes d'autorisation, questions, réglages, dictée et conversation
/// vocale. L'état est tenu sur le fil donné par <c>post</c> (celui de l'interface), où les évènements sont levés.
/// </summary>
public sealed class CodexAgent : IChatAgent
{
    /// <summary>Attente du début d'un tour que Codex a accepté, avant de laisser partir le message suivant.</summary>
    private static readonly TimeSpan TurnStartTimeout = TimeSpan.FromSeconds(10);

    private readonly string _workingDirectory;
    private readonly Action<Action> _post;
    private readonly TimeProvider _clock;
    private readonly Func<IVoicePeer>? _createPeer;
    private readonly CodexConversation _conversation;
    private readonly List<PendingAsk> _asks = [];
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly ConcurrentDictionary<string, bool> _sideThreads = new();
    private IReadOnlyList<CodexSkill> _skills = [];
    private CodexClient _client;
    private CodexDictation? _dictation;
    private TaskCompletionSource? _turnStarted;
    private string? _turnId;
    private bool _cancelRequested;
    private bool _disposed;
    private int _dictationVersion;

    /// <param name="post">Exécute une action sur le fil de l'interface, dans l'ordre des appels.</param>
    /// <param name="createPeer">Micro et liaison vocale, null sans voix.</param>
    public CodexAgent(CodexClient client, string workingDirectory, CodexSettings settings, Action<Action> post,
        Func<IVoicePeer>? createPeer = null, TimeProvider? clock = null)
    {
        _workingDirectory = workingDirectory;
        _post = post;
        _createPeer = createPeer;
        _clock = clock ?? TimeProvider.System;
        Settings = settings;
        Transcript = new CodexTranscript(clock);
        _client = Attach(client);
        _conversation = new CodexConversation(() => _client, () => SessionId, createPeer, post);
    }

    public string? SessionId { get; private set; }

    public bool IsRunning { get; private set; }

    public IReadOnlyList<RelayPermission> Permissions => [.. _asks.Select(ask => ask.Request)];

    public CodexTranscript Transcript { get; }

    AgentTranscript IChatAgent.Transcript => Transcript;

    /// <summary>Réglages en vigueur : ceux du prochain tour.</summary>
    public CodexSettings Settings { get; private set; }

    /// <summary>Conversation vocale dans cette session.</summary>
    public IVoiceConversation Conversation => _conversation;

    /// <summary>Ouvre une page demandée par un serveur MCP et acceptée par l'utilisateur.</summary>
    public Action<string> OpenPage { get; init; } = _ => { };

    public event EventHandler? Changed;

    /// <summary><see cref="Settings"/> a changé.</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>Jauges du forfait envoyées par Codex pendant un tour.</summary>
    public event Action<CodexPlanUsage>? PlanUsageChanged;

    /// <summary>Le tour s'est terminé normalement.</summary>
    public event EventHandler? TurnCompleted;

    /// <summary>Morceau de texte dicté.</summary>
    public event Action<string>? TranscriptionDelta;

    /// <summary>Dictée interrompue d'elle-même.</summary>
    public event Action<string>? TranscriptionFailed;

    /// <summary>Ouvre la session <paramref name="threadId"/> avec son historique, ou une nouvelle.</summary>
    public async Task OpenAsync(string? threadId, string clientVersion)
    {
        await _client.InitializeAsync("HAICtor", clientVersion);
        await OpenThreadAsync(threadId);
    }

    /// <summary>Reprend la session sur un codex app-server relancé.</summary>
    public Task ReopenAsync(CodexClient client, string clientVersion)
    {
        DropAsks();
        IsRunning = false;
        _turnId = null;
        Transcript.Reset();
        _client = Attach(client);
        return OpenAsync(SessionId, clientVersion);
    }

    /// <summary>Ouvre la session sur un codex app-server déjà initialisé (après la connexion au compte).</summary>
    public async Task OpenThreadAsync(string? threadId)
    {
        await _client.RequireAccountAsync();
        var opened = threadId is null
            ? await _client.StartThreadAsync(_workingDirectory, Settings)
            : await _client.ResumeThreadAsync(threadId, _workingDirectory, Settings);
        await PostAsync(() =>
        {
            SessionId = opened.Id;
            if (threadId is not null)
                Transcript.Replay(opened.Thread);
            // Modèle ou niveau laissés à Codex : la barre montre ceux qu'il a pris.
            Settings = Settings with
            {
                Model = Settings.Model.Length > 0 ? Settings.Model : opened.Model,
                Effort = Settings.Effort.Length > 0 ? Settings.Effort : opened.Effort,
            };
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            Publish();
        });
        RefreshSkillsAsync().Forget();
    }

    public Task LoginAsync(Action<string> openPage) => _client.LoginAsync(openPage);

    /// <summary>
    /// Envoie un message : nouveau tour, ou précision au tour en cours. Rend la main quand Codex l'a pris.
    /// <see cref="SessionCommands.Compact"/> lance le compactage de Codex.
    /// </summary>
    public async Task SendAsync(string message)
    {
        if (message.Trim() == SessionCommands.Compact)
        {
            await _client.RequestAsync("thread/compact/start", new JsonObject { ["threadId"] = SessionId });
            return;
        }
        var id = Guid.NewGuid().ToString();
        var input = Input(message, _skills);
        await PostAsync(() =>
        {
            if (!IsRunning)
                BeginTurn();
            Transcript.AddSent(id, message, (string)input[0]!["text"]!);
            Publish();
        });
        await _sending.WaitAsync();
        try
        {
            if (_turnId is { } running && await SteerAsync(running, id, input))
                return;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await PostAsync(() =>
            {
                _turnStarted = started;
                if (!IsRunning)
                    BeginTurn();
            });
            await _client.RequestAsync("turn/start", Settings.ForTurn(new JsonObject
            {
                ["threadId"] = SessionId,
                ["clientUserMessageId"] = id,
                ["input"] = input.DeepClone(),
            }));
            await Task.WhenAny(started.Task, Task.Delay(TurnStartTimeout));
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            await PostAsync(() =>
            {
                Transcript.ForgetSent(id);
                if (_turnId is null)
                    IsRunning = false;
                Publish();
            });
            throw;
        }
        finally
        {
            _sending.Release();
        }
    }

    public async Task CancelAsync()
    {
        if (!IsRunning || SessionId is not { } thread)
            return;
        if (_turnId is not { } turn)
        {
            // Tour pas encore annoncé : interrompu dès qu'il l'est.
            _cancelRequested = true;
            return;
        }
        DropAsks();
        Publish();
        await InterruptAsync(thread, turn);
    }

    public void Answer(RelayPermission request, PermissionAnswer answer)
    {
        if (_asks.Find(ask => ask.Request.Id == request.Id) is not { } pending)
            return;
        _asks.Remove(pending);
        pending.Reply.TrySetResult(pending.Ask.Reply(answer));
        if (pending.Ask.Page is { } page && answer.Choice != PermissionChoice.Deny)
            OpenPage(page);
        if (QuestionTools.Contains(request.Tool))
            Transcript.AddAnswer(CodexRequests.Result(request, answer, _clock.GetUtcNow()));
        Publish();
        if (answer.Interrupt)
            CancelAsync().Forget();
    }

    /// <summary>Change les réglages : la suite de la session les prend, tours lancés à la voix compris.</summary>
    public async Task ApplyAsync(CodexSettings settings)
    {
        if (settings == Settings)
            return;
        Settings = settings;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        if (SessionId is { } thread)
            await _client.RequestAsync("thread/settings/update", settings.ForTurn(new JsonObject { ["threadId"] = thread }));
    }

    public Task RenameAsync(string name) => SessionId is { } thread ? _client.RenameAsync(thread, name) : Task.CompletedTask;

    /// <summary>Demande faite à Codex sur la session en cours.</summary>
    public Task AskAsync(Func<CodexClient, Task> ask) => ask(_client);

    /// <summary>Copie du fil jusqu'à la réponse au message <paramref name="messageId"/>  (copie entière si son tour n'est pas connu).</summary>
    public Task<string> DuplicateAsync(string messageId) =>
        _client.ForkAsync(SessionId ?? throw new InvalidOperationException("Session non ouverte"), Transcript.TurnOf(messageId));

    public Task<CodexPlanUsage?> GetPlanUsageAsync() => _client.GetPlanUsageAsync();

    /// <summary>
    /// Réponse d'un petit modèle à une demande sur la conversation, faite sur une copie jetable : rien dans le fil. Null sans
    /// conversation ou sans modèle.
    /// </summary>
    public async Task<string?> AskOnCopyAsync(string request, CancellationToken cancellation = default) =>
        SessionId is { } thread && !_disposed && ModelCatalog.SmallestCodex() is { } model
            ? await _client.AskOnCopyAsync(thread, model, request, cancellation)
            : null;

    public async Task<string?> StartTranscriptionAsync()
    {
        if (_createPeer is null)
            return "No microphone.";
        var version = ++_dictationVersion;
        var client = _client;
        var dictation = await CodexDictation.StartAsync(client, _createPeer(), _workingDirectory, ModelCatalog.SmallestCodex() ?? "", created =>
        {
            _sideThreads[created.ThreadId] = true;
            created.Delta += text => _post(() =>
            {
                if (version == _dictationVersion)
                    TranscriptionDelta?.Invoke(text);
            });
            created.Failed += error => _post(() =>
            {
                if (version == _dictationVersion)
                    TranscriptionFailed?.Invoke(error);
            });
        });
        if (version == _dictationVersion && !_disposed)
            _dictation = dictation;
        else
            await dictation.CancelAsync();
        return null;
    }

    public async Task<string?> StopTranscriptionAsync()
    {
        if (_dictation is not { } dictation)
            return null;
        _dictation = null;
        await dictation.StopAsync();
        // Le dernier morceau est encore en file vers l'interface.
        await PostAsync(() => { });
        return null;
    }

    public Task CancelTranscriptionAsync()
    {
        _dictationVersion++;
        var dictation = _dictation;
        _dictation = null;
        return dictation?.CancelAsync() ?? Task.CompletedTask;
    }

    /// <summary>Le programme va être arrêté : micro et conversation coupés tout de suite.</summary>
    public void DropVoice()
    {
        _conversation.Drop();
        _dictationVersion++;
        _dictation?.Dispose();
        _dictation = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DropVoice();
        DropAsks();
    }

    /// <summary>
    /// Message au format de Codex : texte, images jointes, et skill s'il commence par son nom ("/nom"). Les autres fichiers
    /// joints restent cités dans le texte, l'agent les lit lui-même.
    /// </summary>
    internal static JsonArray Input(string message, IReadOnlyList<CodexSkill> skills)
    {
        var (text, paths) = ChatMessage.Parse(message);
        var images = paths.Where(path => new ChatAttachment(path).HasPreview).ToList();
        text = ChatMessage.Compose(text, paths.Except(images)).TrimEnd();
        var skill = text.StartsWith('/') ? skills.FirstOrDefault(skill => skill.Name == text[1..].Split([' ', '\n'], 2)[0]) : null;
        // "$nom" est la façon de citer un skill dans un message de Codex.
        var input = new JsonArray(CodexClient.Text(skill is null ? text : "$" + text[1..]));
        if (skill is not null)
            input.Add(new JsonObject { ["type"] = "skill", ["name"] = skill.Name, ["path"] = skill.Path });
        foreach (var image in images)
            input.Add(new JsonObject { ["type"] = "localImage", ["path"] = image });
        return input;
    }

    private CodexClient Attach(CodexClient client)
    {
        client.Notification += (method, parameters) => _post(() =>
        {
            if (client == _client)
                OnNotification(method, parameters);
        });
        client.RequestHandler = OnRequestAsync;
        return client;
    }

    /// <summary>Précision donnée au tour en cours ; faux s'il vient de finir, le message ouvre alors un tour.</summary>
    private async Task<bool> SteerAsync(string turnId, string id, JsonArray input)
    {
        try
        {
            await _client.RequestAsync("turn/steer", new JsonObject
            {
                ["threadId"] = SessionId,
                ["expectedTurnId"] = turnId,
                ["clientUserMessageId"] = id,
                ["input"] = input.DeepClone(),
            });
            return true;
        }
        catch (RpcException exception)
        {
            Log.Info($"Codex : message ajouté au tour refusé, nouveau tour ({exception.Message})");
            return false;
        }
    }

    private async Task InterruptAsync(string thread, string turn)
    {
        try
        {
            await _client.InterruptAsync(thread, turn);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Codex : tour déjà fini ({exception.Message})");
        }
    }

    private void BeginTurn()
    {
        IsRunning = true;
        _cancelRequested = false;
        Transcript.BeginTurn();
    }

    private void OnNotification(string method, JsonElement parameters)
    {
        if (_disposed)
            return;
        if (method == "account/rateLimits/updated")
        {
            if (CodexPlanUsage.Read(parameters) is { } usage)
                PlanUsageChanged?.Invoke(usage);
            return;
        }
        if (method == "skills/changed")
        {
            RefreshSkillsAsync().Forget();
            return;
        }
        if (method == "serverRequest/resolved")
        {
            // Répondue ailleurs, ou tombée avec le tour.
            if (parameters.TryGetProperty("requestId", out var id) && _asks.Find(ask => ask.RpcId == id.GetRawText()) is { } resolved)
            {
                _asks.Remove(resolved);
                resolved.Reply.TrySetResult(resolved.Ask.Dropped);
                Publish();
            }
            return;
        }
        if (SessionId is null || CodexClient.ThreadOf(parameters) != SessionId)
            return;
        Transcript.Apply(method, parameters);
        switch (method)
        {
            // La réponse en cours s'affiche à son propre rythme (LiveReplyChanged).
            case "item/agentMessage/delta" or "item/plan/delta" or "thread/realtime/transcript/delta":
                return;
            case "turn/started":
                OnTurnStarted(parameters);
                break;
            case "turn/completed":
                OnTurnCompleted(parameters);
                break;
        }
        Publish();
    }

    private void OnTurnStarted(JsonElement parameters)
    {
        _turnId = TurnText(parameters, "id");
        // Tour lancé à la voix, ou compactage : aucun message n'est parti de la saisie.
        if (!IsRunning)
            BeginTurn();
        _turnStarted?.TrySetResult();
        if (_cancelRequested && _turnId is { } turn)
        {
            _cancelRequested = false;
            InterruptAsync(SessionId!, turn).Forget();
        }
    }

    private void OnTurnCompleted(JsonElement parameters)
    {
        if (_turnId is not null && _turnId != TurnText(parameters, "id"))
            return;
        _turnId = null;
        _turnStarted?.TrySetResult();
        IsRunning = false;
        DropAsks();
        if (TurnText(parameters, "status") == "completed")
            TurnCompleted?.Invoke(this, EventArgs.Empty);
    }

    private static string? TurnText(JsonElement parameters, string name) =>
        parameters.TryGetProperty("turn", out var turn) ? JsonText.Text(turn, name) : null;

    private Task<JsonNode?> OnRequestAsync(RpcRequest request)
    {
        var reply = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            if (CodexRequests.Read(request, Transcript.ToolsOf) is not { } ask)
            {
                Log.Warning($"Codex : demande inconnue refusée ({request.Method})");
                reply.TrySetResult(null);
                return;
            }
            // Dictée : aucun outil ne doit tourner dans son fil.
            if (_disposed || _sideThreads.ContainsKey(CodexClient.ThreadOf(request.Parameters) ?? ""))
            {
                reply.TrySetResult(ask.Dropped);
                return;
            }
            var relay = new RelayPermission("codex-" + request.Id, _clock.GetLocalNow(), 0, ask.Tool.Name, null, ask.Tool.InputJson,
                ask.CanAlways ? "[]" : null);
            _asks.Add(new PendingAsk(relay, request.Id, ask, reply));
            if (QuestionTools.Contains(relay.Tool))
                Transcript.AddQuestion(relay);
            Publish();
        });
        return reply.Task;
    }

    private async Task RefreshSkillsAsync()
    {
        try
        {
            var skills = await _client.GetSkillsAsync(_workingDirectory);
            _post(() =>
            {
                _skills = skills;
                Transcript.SetSkills([new AgentCommand(SessionCommands.Compact[1..], "Clear conversation history but keep a summary in context"),
                    .. skills.Select(skill => new AgentCommand(skill.Name, skill.Description) { IsSkill = true })]);
            });
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Codex : skills non lus ({exception.Message})");
        }
    }

    private void DropAsks()
    {
        foreach (var ask in _asks)
            ask.Reply.TrySetResult(ask.Ask.Dropped);
        _asks.Clear();
    }

    private void Publish() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Action faite sur le fil de l'interface, attendue.</summary>
    private Task PostAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.TrySetResult();
            }
        });
        return done.Task;
    }

    private sealed record PendingAsk(RelayPermission Request, string RpcId, CodexAsk Ask, TaskCompletionSource<JsonNode?> Reply);
}
