using System.ComponentModel;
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
using HAICtor.Core.Providers.Acp;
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
/// barre de session propose les modes, modèles et niveaux de réflexion que Vibe accepte. Pas de terminal de l'agent.
/// </summary>
internal sealed class VibeSession : IRunningSession, ISessionConsole, ISessionOptionsTarget, IPermissionResponder
{
    private readonly Process _process;
    private readonly JobObject _job;
    private readonly SessionOptions _wanted;
    private bool _disposed;
    private bool _exited;

    /// <param name="vibeAcp">Chemin de vibe-acp.exe.</param>
    /// <param name="variables">Variables de l'environnement de la session, ajoutées à celles de HAICtor.</param>
    /// <param name="options">Choix voulus (mode, modèle, réflexion), appliqués s'ils existent dans Vibe.</param>
    public VibeSession(Session session, string vibeAcp, string workingDirectory, IReadOnlyDictionary<string, string> variables,
        SessionOptions options, TerminalPalette palette, Func<TerminalLaunchSpec> createShellSpec, PastedImageFolder? pastedImages,
        Dispatcher dispatcher)
    {
        Session = session;
        _wanted = options;
        _process = new Process { StartInfo = StartInfo(vibeAcp, workingDirectory, variables), EnableRaisingEvents = true };
        _job = new JobObject();
        _process.Start();
        try
        {
            _job.AddProcess(_process);
        }
        catch (Win32Exception)
        {
            _process.Kill(entireProcessTree: true);
            _job.Dispose();
            _process.Dispose();
            throw;
        }
        _process.Exited += (_, _) => dispatcher.BeginInvoke(OnExited);
        DrainErrors(_process.StandardError).Forget();
        var connection = new AcpConnection(_process.StandardOutput, _process.StandardInput);
        connection.Closed += _ => dispatcher.BeginInvoke(OnExited);
        Agent = new VibeAgent(new AcpClient(connection), workingDirectory, action => dispatcher.BeginInvoke(action));
        connection.Start();

        Shell = new CommandShell(createShellSpec, palette);
        Controls = new SessionControls(this, new SessionOptions { PermissionMode = options.PermissionMode })
        {
            PermissionModeChoices = [],
            ModelChoices = [],
            EffortChoices = [],
            LoginMessageKey = "Mistral Vibe is not connected to your Mistral account.",
        };
        Changes = new DiffViewModel(workingDirectory, text => SendTextAsync(text, submit: true));
        Memory = new MemoryViewModel(MemoryScope.ForProject(workingDirectory, TranscriptLocator.ProjectsRoot()), ShellLauncher.Open);
        Files = new Core.Preview.FilesViewModel(workingDirectory, ShellLauncher.Open);
        Chat = new ChatViewModel(this, this, pastedImages) { HasTerminal = false };
        Chat.Input.Controls = Controls;
        Chat.Input.SetProject(workingDirectory, TranscriptLocator.ConfigDirectory());
        Chat.Input.AgentCommands = [];
        View = new SessionView(Chat, null, RunInShellAsync);
        Agent.Changed += (_, _) => OnAgentChanged();
        Agent.OptionsChanged += (_, _) => OnOptionsChanged();
        Agent.Transcript.UsageChanged += (_, _) => Controls.ContextPercent = Agent.Transcript.Usage?.ContextPercent;
        Agent.Transcript.CommandsChanged += (_, _) => Chat.Input.AgentCommands = Agent.Transcript.Commands
            .Select(command => new Core.Chat.Input.CompletionItem("/" + command.Name, command.Description,
                command.Name.Contains(':') ? Core.Chat.Input.CompletionKind.Skill : Core.Chat.Input.CompletionKind.Command))
            .ToList();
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

    public long MemoryBytes => _job.IsDisposed ? 0 : _job.GetMemoryUsage().WorkingSetBytes + Shell.MemoryBytes;

    /// <summary>État pour la barre latérale : autorisation en attente, tour en cours, sinon au repos.</summary>
    public SessionState State => Agent.Permissions.Count > 0 ? SessionState.WaitingForInput
        : Agent.IsRunning ? SessionState.Running
        : SessionState.Idle;

    /// <summary>Un tour a commencé ou fini, une demande d'autorisation est arrivée ou partie (fil de l'interface).</summary>
    public event EventHandler? StateChanged;

    /// <summary>vibe-acp s'est arrêté (fil de l'interface).</summary>
    public event EventHandler? Exited;

    /// <summary>Le compte Mistral n'est pas connecté : le bandeau de connexion est affiché.</summary>
    public event EventHandler? LoginRequired;

    /// <summary>Quota du forfait relu après un tour.</summary>
    public event EventHandler<VibePlanUsage?>? PlanUsageChanged;

    /// <summary>
    /// Ouvre la session Vibe (nouvelle ou reprise), applique les choix voulus puis rend la saisie. Faux si le compte
    /// n'est pas connecté (<see cref="LoginRequired"/>) ou si Vibe a refusé.
    /// </summary>
    public async Task<bool> OpenAsync()
    {
        try
        {
            await Agent.OpenAsync(Session.VibeSessionId, AboutContent.Version);
        }
        catch (AcpException exception) when (exception.Code == AcpClient.AuthRequiredCode)
        {
            Log.Info($"Session Mistral \"{Session.Name}\" : compte Mistral non connecté");
            Controls.ReportLoginRequired(DateTimeOffset.Now);
            LoginRequired?.Invoke(this, EventArgs.Empty);
            return false;
        }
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
        if (_disposed)
            return;
        if (!submit)
        {
            if (text == "\e")
                await Agent.CancelAsync();
            return;
        }
        if (text.Length == 0)
            return;
        try
        {
            await Agent.PromptAsync(text);
        }
        catch (Exception exception) when (exception is AcpException or IOException)
        {
            Log.Error($"Session Mistral \"{Session.Name}\" : message refusé", exception);
            Agent.Transcript.AddNotice("Mistral Vibe", exception.Message);
            OnAgentChanged();
            return;
        }
        await RefreshPlanUsageAsync();
    }

    public Task SendQuietCommandAsync(string command) => _disposed ? Task.CompletedTask : Agent.QuietCommandAsync(command);

    public Task SetPermissionModeAsync(PermissionMode mode)
    {
        var available = Agent.Options.FirstOrDefault(option => option.Id == VibeModes.ConfigId)?.Choices.Select(c => c.Value).ToList() ?? [];
        return VibeModes.Choose(mode, available) is { } value ? SetAsync(VibeModes.ConfigId, value) : Task.CompletedTask;
    }

    public Task SetModelAsync(string model) => SetChoiceAsync(VibeAgent.ModelConfigId, model);

    public Task SetEffortAsync(string effort) => SetChoiceAsync(VibeAgent.ThinkingConfigId, effort);

    public void Answer(RelayPermission request, PermissionAnswer answer) => Agent.Answer(request, answer.Choice);

    /// <summary>Pas de terminal où poser la question : la demande est refusée.</summary>
    public void Release(RelayPermission request) => Agent.Answer(request, PermissionChoice.Deny);

    /// <summary>Pause demandée : Vibe n'en a pas, le tour est arrêté.</summary>
    public void Pause(bool requested)
    {
        if (requested && !_disposed)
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
        if (_disposed)
            return;
        try
        {
            var usage = await Agent.RefreshPlanUsageAsync();
            ShowPlanUsage(usage);
            PlanUsageChanged?.Invoke(this, usage);
        }
        catch (Exception exception) when (exception is AcpException or IOException)
        {
            Log.Info($"Session Mistral \"{Session.Name}\" : quota du forfait non lu ({exception.Message})");
        }
    }

    /// <summary>Quota du forfait vers la barre : pourcentage et date de renouvellement, "inconnu" si la réponse ne se lit plus.</summary>
    public void ShowPlanUsage(VibePlanUsage? usage)
    {
        var text = Core.Localization.Localizer.Instance;
        Controls.PlanPercent = usage?.Percent;
        Controls.PlanText = usage is null
            ? text["Vibe plan: unknown"]
            : text.Format("Vibe plan {0} %", usage.Percent.ToString("0", System.Globalization.CultureInfo.CurrentCulture));
        Controls.PlanToolTip = usage?.ResetsOn is { } resets
            ? text.Format("Renewed on {0}", resets.ToString("d", System.Globalization.CultureInfo.CurrentCulture))
            : null;
    }

    /// <summary>Mode, modèle et réflexion voulus, envoyés seulement s'ils existent dans Vibe et diffèrent de l'actuel.</summary>
    private async Task ApplyWantedAsync()
    {
        try
        {
            if (VibeModes.FromVibe(Current(VibeModes.ConfigId)) != _wanted.PermissionMode)
                await SetPermissionModeAsync(_wanted.PermissionMode);
            await SetChoiceAsync(VibeAgent.ModelConfigId, _wanted.Model);
            await SetChoiceAsync(VibeAgent.ThinkingConfigId, _wanted.Effort);
        }
        catch (Exception exception) when (exception is AcpException or IOException)
        {
            Log.Info($"Session Mistral \"{Session.Name}\" : réglages non appliqués ({exception.Message})");
        }
    }

    private Task SetChoiceAsync(string configId, string value)
    {
        var option = Agent.Options.FirstOrDefault(o => o.Id == configId);
        return option is not null && value.Length > 0 && value != option.Current && option.Choices.Any(c => c.Value == value)
            ? SetAsync(configId, value)
            : Task.CompletedTask;
    }

    private async Task SetAsync(string configId, string value)
    {
        if (!_disposed)
            await Agent.SetOptionAsync(configId, value);
    }

    private string? Current(string configId) => Agent.Options.FirstOrDefault(option => option.Id == configId)?.Current;

    private void OnAgentChanged()
    {
        if (_disposed)
            return;
        var entries = Agent.Transcript.TakeReady();
        if (entries.Count > 0)
            Chat.Apply(entries, restarted: false);
        var permissions = Agent.Permissions;
        var state = Agent.IsRunning || permissions.Count > 0 ? SessionState.Running : SessionState.Idle;
        Chat.ApplyRelay(new HookSnapshot(state, DateTimeOffset.Now, permissions.Count > 0), permissions);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Réglages appliqués par Vibe vers la barre : listes proposées et valeurs en cours.</summary>
    private void OnOptionsChanged()
    {
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeModes.ConfigId) is { } mode)
            Controls.PermissionModeChoices = VibeModes.Offered(mode.Choices.Select(c => c.Value))
                .Select(m => SessionCommands.PermissionModes.First(choice => choice.Value == m)).ToList();
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeAgent.ModelConfigId) is { } model)
            Controls.ModelChoices = model.Choices.Select(c => new SessionChoice<string>(c.Value, c.Name)).ToList();
        if (Agent.Options.FirstOrDefault(o => o.Id == VibeAgent.ThinkingConfigId) is { } thinking)
            Controls.EffortChoices = thinking.Choices.Select(c => new SessionChoice<string>(c.Value, c.Name)).ToList();
        Controls.SyncApplied(VibeModes.FromVibe(Current(VibeModes.ConfigId)), Current(VibeAgent.ModelConfigId),
            Current(VibeAgent.ThinkingConfigId));
    }

    private void OnExited()
    {
        if (_exited || _disposed)
            return;
        _exited = true;
        Exited?.Invoke(this, EventArgs.Empty);
    }

    private static ProcessStartInfo StartInfo(string vibeAcp, string workingDirectory, IReadOnlyDictionary<string, string> variables)
    {
        var info = new ProcessStartInfo(vibeAcp)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        info.Environment["PATH"] = Core.Prerequisites.ExecutableLocator.RegistryPath();
        foreach (var (name, value) in variables)
            info.Environment[name] = value;
        // Échanges ACP en UTF-8 quelle que soit la page de code de la console.
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        return info;
    }

    /// <summary>Sortie d'erreur lue jusqu'au bout (un tampon plein bloquerait vibe-acp), dernières lignes au journal.</summary>
    private async Task DrainErrors(StreamReader errors)
    {
        string? last = null;
        try
        {
            while (await errors.ReadLineAsync() is { } line)
                if (line.Length > 0)
                    last = line;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        if (last is not null && !_disposed)
            Log.Info($"Session Mistral \"{Session.Name}\" : vibe-acp arrêté ({last})");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Chat.Dispose();
        Agent.Dispose();
        Changes.Dispose();
        Memory.Dispose();
        Files.Dispose();
        Shell.Dispose();
        _job.Terminate();
        _job.Dispose();
        _process.Dispose();
    }
}
