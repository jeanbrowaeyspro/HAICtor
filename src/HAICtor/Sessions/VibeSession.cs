using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;
using HAICtor.Core.Memory;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;
using HAICtor.Dialogs;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>
/// Session Mistral Vibe en cours : vibe-acp lancé sans fenêtre (tout son arbre de processus dans un Job Object),
/// piloté par ACP. Le chat reçoit le fil converti, les demandes d'autorisation deviennent les cartes du chat, et la
/// barre de session propose les modes, modèles et niveaux de réflexion que Vibe accepte. Le terminal de l'agent est
/// l'interface texte de Vibe sur la même session : vibe-acp est arrêté tant qu'elle est affichée (les deux écriraient
/// la session en même temps), puis relancé au retour au chat, qui reprend le fil rejoué par Vibe.
/// </summary>
internal sealed class VibeSession : IRunningSession, ISessionConsole, ISessionOptionsTarget, IPermissionResponder
{
    private readonly string _vibeAcp;
    private readonly string _workingDirectory;
    private readonly IReadOnlyDictionary<string, string> _variables;
    private readonly Dispatcher _dispatcher;
    private readonly SessionOptions _wanted;
    private readonly AgentThreads _threads;
    private List<TranscriptEntry> _thread = [];
    private VibeProcess? _vibe;
    private bool _inTerminal;
    private bool _replaying;
    private bool _disposed;
    private bool _exited;
    private int _suggestionVersion;

    /// <summary>Réglage "Suggérer le prochain message des sessions Mistral" : un prompt de plus sur le forfait à chaque tour.</summary>
    public Func<bool> Suggests { get; init; } = () => false;

    /// <param name="vibeAcp">Chemin de vibe-acp.exe.</param>
    /// <param name="variables">Variables de l'environnement de la session, ajoutées à celles de HAICtor.</param>
    /// <param name="options">Choix voulus (mode, modèle, réflexion), appliqués s'ils existent dans Vibe.</param>
    public VibeSession(Session session, string vibeAcp, string workingDirectory, IReadOnlyDictionary<string, string> variables,
        SessionOptions options, TerminalPalette palette, Func<TerminalLaunchSpec> createShellSpec, PastedImageFolder? pastedImages,
        Dispatcher dispatcher, AgentThreads threads)
    {
        _threads = threads;
        Session = session;
        _wanted = options;
        _vibeAcp = vibeAcp;
        _workingDirectory = workingDirectory;
        _variables = variables;
        _dispatcher = dispatcher;
        _vibe = StartVibe();
        try
        {
            Agent = new VibeAgent(_vibe.Client, workingDirectory, action => dispatcher.BeginInvoke(action),
                imageDirectory: pastedImages?.Directory);

            Shell = new CommandShell(createShellSpec, palette);
            Console = new CommandShell(ConsoleSpec, palette);
            Controls = new SessionControls(this, options)
            {
                Provider = SessionProvider.Mistral,
                PermissionModeChoices = [],
                LoginMessageKey = "Mistral Vibe is not connected to your Mistral account.",
            };
            Changes = new DiffViewModel(workingDirectory, text => SendTextAsync(text, submit: true));
            Memory = new MemoryViewModel(MemoryScope.ForProject(workingDirectory, TranscriptLocator.ProjectsRoot()), ShellLauncher.Open);
            Files = new Core.Preview.FilesViewModel(workingDirectory, ShellLauncher.Open);
            Chat = new ChatViewModel(this, this, pastedImages, transcriber: Agent);
            Chat.Input.Controls = Controls;
            Chat.Input.SetProject(workingDirectory, TranscriptLocator.ConfigDirectory());
            Chat.Input.AgentCommands = [];
            View = new SessionView(Chat, null, RunInShellAsync) { LaunchesTerminal = true };
            Console.StateChanged += (_, _) =>
            {
                if (Console.HasStopped && Chat.IsTerminalShown)
                    Chat.IsTerminalShown = false;
            };
            // Fil gardé par HAICtor affiché tout de suite, remplacé par celui que Vibe rejoue à l'ouverture.
            if (session.VibeSessionId is { } saved)
            {
                _thread = [.. threads.Read(saved)];
                Chat.Apply(_thread, restarted: false);
            }
            Chat.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ChatViewModel.IsTerminalShown))
                    OnViewSwitched();
            };
            Agent.Changed += (_, _) => OnAgentChanged();
            Agent.OptionsChanged += (_, _) => OnOptionsChanged();
            Agent.Transcript.UsageChanged += (_, _) => Controls.ContextPercent = Agent.Transcript.Usage?.ContextPercent;
            Agent.Transcript.CommandsChanged += (_, _) => Chat.Input.AgentCommands = Agent.Transcript.Commands
                .Select(command => new Core.Chat.Input.CompletionItem("/" + command.Name, command.Description,
                    command.Name.Contains(':') ? Core.Chat.Input.CompletionKind.Skill : Core.Chat.Input.CompletionKind.Command))
                .ToList();
        }
        catch
        {
            // Personne ne pourra arrêter cette session : vibe-acp ne doit pas lui survivre.
            _vibe.Dispose();
            throw;
        }
    }

    public Session Session { get; }

    public VibeAgent Agent { get; }

    public ChatViewModel Chat { get; }

    public SessionView View { get; }

    public SessionControls Controls { get; }

    public DiffViewModel Changes { get; }

    public MemoryViewModel Memory { get; }

    public Core.Preview.FilesViewModel Files { get; }

    public CommandShell Shell { get; }

    /// <summary>Interface texte de Vibe sur la session, lancée à l'affichage du terminal.</summary>
    public CommandShell Console { get; }

    public long MemoryBytes => (_vibe?.MemoryBytes ?? 0) + Shell.MemoryBytes + Console.MemoryBytes;

    public IReadOnlyList<int> ProcessIds => [.. _vibe?.ProcessIds ?? [], .. Shell.ProcessIds, .. Console.ProcessIds];

    /// <summary>État pour la barre latérale : autorisation en attente, tour en cours, sinon au repos.</summary>
    public SessionState State => Agent.Permissions.Count > 0 ? SessionState.WaitingForInput
        : Agent.IsRunning ? SessionState.Running
        : SessionState.Idle;

    public DateTimeOffset? IdleSince { get; set; }

    public WaitReason WaitReason => Agent.Permissions.Count > 0 ? WaitReason.Permission : WaitReason.Finished;

    /// <summary>
    /// Rien ne serait perdu à l'arrêt : session ouverte dans Vibe (sa reprise la retrouve), aucun tour, message ni
    /// demande en attente, chat affiché et non l'interface texte.
    /// </summary>
    public bool IsAtRest => Agent.SessionId is not null && State == SessionState.Idle && !Chat.IsStarting && !_inTerminal;

    /// <summary>Un tour a commencé ou fini, une demande d'autorisation est arrivée ou partie (fil de l'interface).</summary>
    public event EventHandler? StateChanged;

    /// <summary>vibe-acp s'est arrêté (fil de l'interface).</summary>
    public event EventHandler? Exited;

    /// <summary>Quota du forfait relu après un tour.</summary>
    public event EventHandler<VibePlanUsage?>? PlanUsageChanged;

    /// <summary>
    /// Ouvre la session Vibe (nouvelle ou reprise), applique les choix voulus puis rend la saisie. Faux si le compte
    /// n'est pas connecté (bandeau de connexion affiché) ou si Vibe a refusé.
    /// </summary>
    public async Task<bool> OpenAsync()
    {
        var resumed = Session.VibeSessionId is not null;
        _replaying = resumed;
        try
        {
            await Agent.OpenAsync(Session.VibeSessionId, AboutContent.Version);
        }
        catch (RpcException exception) when (exception.Code == AcpClient.AuthRequiredCode)
        {
            Log.Info($"Session Mistral \"{Session.Name}\" : compte Mistral non connecté");
            Controls.ReportLoginRequired(DateTimeOffset.Now);
            return false;
        }
        finally
        {
            _replaying = false;
        }
        if (resumed)
            TakeReplay();
        await ApplyWantedAsync();
        Chat.Ready();
        RefreshPlanUsageAsync().Forget();
        return true;
    }

    /// <summary>Connexion au compte Mistral par le navigateur, puis ouverture de la session.</summary>
    public async Task<bool> LoginAsync()
    {
        await Agent.LoginAsync();
        Controls.ReportLoggedIn(DateTimeOffset.Now);
        return await OpenAsync();
    }

    /// <summary>Message validé : envoyé à Vibe. Échap seul (bouton d'arrêt) : le tour est arrêté.</summary>
    public async Task SendTextAsync(string text, bool submit)
    {
        if (_disposed || _inTerminal)
            return;
        if (!submit)
        {
            if (text == "\e")
                await Agent.CancelAsync();
            return;
        }
        if (text.Length == 0)
            return;
        var suggestionVersion = Interlocked.Increment(ref _suggestionVersion);
        ShowSuggestion(suggestionVersion, null);
        try
        {
            var stop = await Agent.PromptAsync(text);
            await RefreshPlanUsageAsync();
            if (stop == "end_turn" && Suggests())
                RefreshSuggestionAsync(suggestionVersion).Forget();
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            if (_inTerminal)
                return;
            Log.Error($"Session Mistral \"{Session.Name}\" : message refusé", exception);
            Agent.Transcript.AddNotice("Mistral Vibe", exception.Message);
            OnAgentChanged();
            return;
        }
    }

    public Task SendQuietCommandAsync(string command) => _disposed || _inTerminal ? Task.CompletedTask : Agent.QuietCommandAsync(command);

    public Task SetPermissionModeAsync(PermissionMode mode)
    {
        var available = Agent.Options.FirstOrDefault(option => option.Id == VibeModes.ConfigId)?.Choices.Select(c => c.Value).ToList() ?? [];
        // Chaque choix est transmis, y compris pendant un tour : l'agent le garde et l'envoie à la pause suivante
        // (VibeAgent.SetOptionAsync), un retour au mode en vigueur annulant un choix en attente.
        return VibeModes.Choose(mode, available) is { } value ? SetAsync(VibeModes.ConfigId, value) : Task.CompletedTask;
    }

    public Task SetModelAsync(string model)
    {
        if (_leaving)
            return Task.CompletedTask;
        return SetChoiceAsync(VibeAgent.ModelConfigId, model);
    }

    /// <summary>La conversation a un fil à résumer, ou un tour en cours.</summary>
    public bool HasThread => _thread.Count > 0 || Agent.IsRunning;

    /// <summary>
    /// Résumé de la conversation par le plus petit modèle Mistral, sans rien montrer dans le fil, avant le passage à
    /// l'autre fournisseur : la barre ne suit pas les choix de Vibe pendant ce temps. Null sur un échec. Le modèle
    /// d'avant revient dans tous les cas.
    /// </summary>
    public async Task<string?> SummarizeAsync(string request)
    {
        if (_disposed || _inTerminal)
            return null;
        _leaving = true;
        string? summary = null;
        try
        {
            if (ModelCatalog.SmallestMistral() is { } smallest)
                await SetChoiceAsync(VibeAgent.ModelConfigId, smallest);
            var reply = await Agent.QuietCommandAsync(request);
            summary = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Error($"Session Mistral \"{Session.Name}\" : résumé en échec", exception);
        }
        // Modèle d'avant remis, ou le modèle Mistral choisi pendant le résumé (bascule abandonnée).
        if ((Controls.ModelBeforeSwitch ?? Controls.Model) is { Length: > 0 } back && !_disposed)
        {
            try
            {
                await SetChoiceAsync(VibeAgent.ModelConfigId, back);
            }
            catch (Exception exception) when (exception is RpcException or IOException)
            {
                Log.Info($"Session Mistral \"{Session.Name}\" : modèle d'avant le résumé non remis ({exception.Message})");
            }
        }
        _leaving = false;
        if (!_disposed)
            OnOptionsChanged();
        return summary;
    }

    private bool _leaving;

    public Task SetEffortAsync(string effort) => SetChoiceAsync(VibeAgent.ThinkingConfigId, effort);

    public void Answer(RelayPermission request, PermissionAnswer answer) => Agent.Answer(request, answer.Choice);

    /// <summary>Pas de terminal où poser la question : la demande est refusée.</summary>
    public void Release(RelayPermission request) => Agent.Answer(request, PermissionChoice.Deny);

    /// <summary>Pause demandée : Vibe n'en a pas, le tour est arrêté.</summary>
    public void Pause(bool requested)
    {
        if (requested && !_disposed && !_inTerminal)
            Agent.CancelAsync().Forget();
    }

    /// <summary>Commande exécutée dans le terminal de commandes de la session (onglet "Terminal").</summary>
    public event EventHandler? ShellRequested;

    public Task RunInShellAsync(string command)
    {
        if (_disposed)
            return Task.CompletedTask;
        ShellRequested?.Invoke(this, EventArgs.Empty);
        return Shell.RunAsync(command);
    }

    private async Task RefreshPlanUsageAsync()
    {
        if (_disposed || _inTerminal)
            return;
        try
        {
            var usage = await Agent.RefreshPlanUsageAsync();
            PlanUsageChanged?.Invoke(this, usage);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Session Mistral \"{Session.Name}\" : quota du forfait non lu ({exception.Message})");
        }
    }

    /// <summary>Suggestion du prochain message, calculée sans attendre dans la session temporaire de <see cref="VibeAgent"/>.</summary>
    private async Task RefreshSuggestionAsync(int version)
    {
        if (_disposed || _inTerminal || version != Volatile.Read(ref _suggestionVersion))
            return;
        try
        {
            var request = await _dispatcher.InvokeAsync(() => !_disposed && !_inTerminal
                && version == Volatile.Read(ref _suggestionVersion) ? VibePromptSuggestion.Request(_thread) : null);
            if (request is null)
                return;
            var suggestion = VibePromptSuggestion.Clean(await Agent.SuggestAsync(request));
            ShowSuggestion(version, suggestion);
        }
        // Session fermée pendant le calcul : client disposé (ObjectDisposedException) ou demande annulée.
        catch (Exception exception) when (exception is RpcException or IOException or InvalidOperationException
                                              || (_disposed && exception is OperationCanceledException))
        {
            if (!_disposed)
                Log.Info($"Session Mistral \"{Session.Name}\" : suggestion non générée ({exception.Message})");
        }
    }

    /// <summary>Affiche une suggestion seulement si le tour qui l'a produite est toujours le dernier.</summary>
    private void ShowSuggestion(int version, string? suggestion) => _dispatcher.BeginInvoke(() =>
    {
        if (!_disposed && version == Volatile.Read(ref _suggestionVersion))
            Chat.SetSuggestion(suggestion);
    });

    /// <summary>Mode, modèle et réflexion voulus, envoyés seulement s'ils existent dans Vibe et diffèrent de l'actuel.</summary>
    private async Task ApplyWantedAsync()
    {
        try
        {
            if (VibeModes.FromVibe(Current(VibeModes.ConfigId)) != _wanted.PermissionMode)
                await SetPermissionModeAsync(_wanted.PermissionMode);
            await SetChoiceAsync(VibeAgent.ModelConfigId, _wanted.Model);
            await SetChoiceAsync(VibeAgent.ThinkingConfigId, ModelCatalog.NearestEffort(_wanted.Effort, Current(VibeAgent.ModelConfigId)));
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Session Mistral \"{Session.Name}\" : réglages non appliqués ({exception.Message})");
        }
    }

    /// <summary>
    /// Valeur proposée par Vibe envoyée si elle diffère de l'actuelle, ou si un autre choix de ce réglage attend la
    /// pause suivante (un retour à la valeur en vigueur pendant un tour l'annule, <see cref="VibeAgent.SetOptionAsync"/>).
    /// </summary>
    private Task SetChoiceAsync(string configId, string value)
    {
        var option = Agent.Options.FirstOrDefault(o => o.Id == configId);
        return option is not null && value.Length > 0 && option.Choices.Any(c => c.Value == value)
               && (value != option.Current || Agent.IsPending(configId))
            ? SetAsync(configId, value)
            : Task.CompletedTask;
    }

    private async Task SetAsync(string configId, string value)
    {
        if (!_disposed && !_inTerminal)
            await Agent.SetOptionAsync(configId, value);
    }

    private string? Current(string configId) => Agent.Options.FirstOrDefault(option => option.Id == configId)?.Current;

    private void OnAgentChanged()
    {
        if (_disposed || _replaying)
            return;
        var entries = Agent.Transcript.TakeReady();
        if (entries.Count > 0)
        {
            Chat.Apply(entries, restarted: false);
            _thread.AddRange(entries);
            SaveThread();
        }
        var permissions = Agent.Permissions;
        var state = Agent.IsRunning || permissions.Count > 0 ? SessionState.Running : SessionState.Idle;
        Chat.ApplyRelay(new HookSnapshot(state, DateTimeOffset.Now, permissions.Count > 0), permissions);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Réglages appliqués par Vibe vers la barre : listes proposées et valeurs en cours.</summary>
    private void OnOptionsChanged()
    {
        if (_leaving)
            return;
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeModes.ConfigId) is { } mode)
            Controls.PermissionModeChoices = VibeModes.Offered(mode.Choices.Select(c => c.Value))
                .Select(m => SessionCommands.PermissionModes.First(choice => choice.Value == m)).ToList();
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeAgent.ModelConfigId) is { } model)
        {
            ModelCatalog.SetMistral(model.Choices);
            Controls.ModelChoices = ModelCatalog.ChoicesFor(Controls.Model);
        }
        // Bascule demandée : les niveaux affichés sont ceux du modèle choisi chez l'autre fournisseur.
        if (Controls.ModelBeforeSwitch is null && Agent.Options.FirstOrDefault(o => o.Id == VibeAgent.ThinkingConfigId) is { } thinking)
            Controls.EffortChoices = thinking.Choices.Select(c => new SessionChoice<string>(c.Value, c.Name)).ToList();
        Controls.SyncApplied(VibeModes.FromVibe(Current(VibeModes.ConfigId)), Current(VibeAgent.ModelConfigId),
            Current(VibeAgent.ThinkingConfigId));
    }

    private VibeProcess StartVibe()
    {
        // Dictée activée pour les seules sessions de HAICtor, sans toucher à la configuration de Vibe.
        var variables = new Dictionary<string, string>(_variables) { ["VIBE_VOICE_MODE_ENABLED"] = "true" };
        var vibe = new VibeProcess(_vibeAcp, _workingDirectory, variables, $"Session Mistral \"{Session.Name}\"");
        vibe.Exited += (_, _) => _dispatcher.BeginInvoke(() =>
        {
            if (vibe == _vibe)
                OnExited();
        });
        return vibe;
    }

    /// <summary>Interface texte de Vibe reprise sur la session en cours, avec les variables de son environnement.</summary>
    private TerminalLaunchSpec ConsoleSpec()
    {
        var variables = _variables.ToDictionary(pair => pair.Key, pair => (string?)pair.Value);
        variables["PATH"] = Core.Prerequisites.ExecutableLocator.RegistryPath();
        return new TerminalLaunchSpec(Core.Prerequisites.ExternalTools.Shared.Vibe ?? "vibe", ["--resume", Agent.SessionId!],
            _workingDirectory, variables);
    }

    private void OnViewSwitched()
    {
        if (Chat.IsTerminalShown)
            EnterTerminal();
        else
            LeaveTerminalAsync().Forget();
    }

    /// <summary>
    /// Terminal demandé : le tour en cours s'arrête avec vibe-acp, puis l'interface texte de Vibe reprend la session.
    /// Session pas encore ouverte (compte non connecté) : le chat reste affiché.
    /// </summary>
    private void EnterTerminal()
    {
        if (_disposed || _inTerminal || _vibe is null || Agent.SessionId is null)
        {
            if (!_inTerminal)
                _dispatcher.BeginInvoke(() => Chat.IsTerminalShown = false);
            return;
        }
        _inTerminal = true;
        Chat.Dictation.Cancel();
        var vibe = _vibe;
        _vibe = null;
        vibe.Dispose();
        if (Console.EnsureStarted())
        {
            View.SetTerminal(Console.Terminal);
            Log.Info($"Session Mistral \"{Session.Name}\" : interface texte de Vibe affichée");
            return;
        }
        Agent.Transcript.AddNotice("Mistral Vibe", Console.StartError ?? "");
        _dispatcher.BeginInvoke(() => Chat.IsTerminalShown = false);
    }

    /// <summary>Retour au chat : l'interface texte est arrêtée, vibe-acp relancé, le fil rejoué par Vibe remplace l'ancien.</summary>
    private async Task LeaveTerminalAsync()
    {
        if (_disposed || !_inTerminal)
            return;
        Console.Stop();
        View.SetTerminal(null);
        _vibe = StartVibe();
        _replaying = true;
        try
        {
            await Agent.ReopenAsync(_vibe.Client, AboutContent.Version);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Error($"Session Mistral \"{Session.Name}\" : reprise après le terminal refusée", exception);
            Agent.Transcript.AddNotice("Mistral Vibe", exception.Message);
        }
        finally
        {
            _replaying = false;
            _inTerminal = false;
        }
        if (_disposed)
            return;
        TakeReplay();
        OnAgentChanged();
        RefreshPlanUsageAsync().Forget();
    }

    /// <summary>
    /// Fil rejoué par Vibe à la reprise : il remplace celui du chat et sa copie. Rien de rejoué (session perdue par
    /// Vibe) : la copie reste affichée.
    /// </summary>
    private void TakeReplay()
    {
        Agent.Transcript.Flush();
        var replayed = Agent.Transcript.TakeReady();
        if (replayed.Count == 0)
            return;
        Chat.Apply(replayed, restarted: true);
        _thread = [.. replayed];
        SaveThread();
    }

    private void SaveThread()
    {
        if (Agent.SessionId is { } id)
            _threads.Save(id, _thread);
    }

    private void OnExited()
    {
        if (_exited || _disposed)
            return;
        _exited = true;
        Exited?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Interlocked.Increment(ref _suggestionVersion);
        _disposed = true;
        Chat.Dispose();
        Agent.Dispose();
        Changes.Dispose();
        Memory.Dispose();
        Files.Dispose();
        Shell.Dispose();
        Console.Dispose();
        _vibe?.Dispose();
    }
}
