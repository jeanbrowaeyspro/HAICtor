using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Vibe;

namespace HAICtor.Sessions;

/// <summary>Sessions Mistral Vibe : lancées, affichées et arrêtées à côté des sessions Claude Code.</summary>
internal sealed partial class SessionManager
{
    private readonly Dictionary<Guid, VibeSession> _vibe = [];

    /// <summary>Sessions Mistral dont vibe-acp tourne.</summary>
    public IReadOnlyCollection<VibeSession> Vibe => _vibe.Values;

    /// <summary>Dernier quota du forfait Mistral Vibe lu, null tant qu'il n'est pas connu.</summary>
    public VibePlanUsage? MistralPlanUsage { get; private set; }

    /// <summary>Le quota du forfait Mistral Vibe a été relu.</summary>
    public event EventHandler? MistralPlanUsageChanged;

    /// <summary>Session qui tourne, quel que soit son agent.</summary>
    public IRunningSession? FindRunning(Session session) =>
        (IRunningSession?)Find(session) ?? _vibe.GetValueOrDefault(session.Id);

    private VibeSession? FindVibe(Session session) => _vibe.GetValueOrDefault(session.Id);

    /// <summary>Copies des fils Mistral gardées par HAICtor.</summary>
    private VibeThreads VibeThreads => _vibeThreads ??= new VibeThreads(_store.Paths.VibeThreadsDirectory);

    private VibeThreads? _vibeThreads;

    /// <summary>
    /// Lance vibe-acp pour la session et l'affiche : nouvelle session Vibe, ou reprise (historique rejoué) si elle a déjà
    /// tourné. <paramref name="prompt"/> part dès que la session est ouverte.
    /// </summary>
    private void StartVibe(Session session, string? prompt)
    {
        if (ExternalTools.Shared.VibeAcp is not { } executable)
        {
            ShowHistory(session);
            _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance["Mistral Vibe is not installed."]);
            return;
        }
        var info = _store.GetLaunchInfo(session);
        VibeSession vibe;
        try
        {
            vibe = new VibeSession(session, executable, info.WorkingDirectory, info.EnvironmentVariables,
                info.Options ?? new Core.Sessions.SessionOptions(), Palette, () => CreateShellSpec(info), _pastedImages, Dispatcher,
                VibeThreads);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error($"Lancement de la session Mistral \"{session.Name}\" en échec", exception);
            ShowHistory(session);
            _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance.Format("Mistral Vibe could not be started: {0}", exception.Message));
            return;
        }
        Log.Info($"Session Mistral \"{session.Name}\" lancée");
        _vibe.Add(session.Id, vibe);
        if (_drafts.Remove(session.Id, out var draft) && prompt is null)
            vibe.Chat.SetDraft(draft);
        vibe.Exited += (_, _) => EndVibe(vibe);
        vibe.StateChanged += (_, _) => RefreshVibeState(vibe);
        vibe.ShellRequested += (_, _) => ShellRequested?.Invoke(this, null);
        vibe.PlanUsageChanged += (_, usage) =>
        {
            MistralPlanUsage = usage;
            MistralPlanUsageChanged?.Invoke(this, EventArgs.Empty);
        };
        vibe.Controls.OptionsChanged += (_, _) => _store.SetLaunchOptions(session, vibe.Controls.Options);
        WatchProviderSwitch(vibe);
        vibe.Controls.LoginRequested += (_, _) => OpenVibeAsync(vibe, login: true).Forget();
        // Titre donné par Vibe : nom de la session s'il n'a pas été choisi, comme pour Claude.
        vibe.Agent.Transcript.TitleChanged += (_, _) => Dispatcher.BeginInvoke(() => _store.ApplyTitle(session, vibe.Agent.Transcript.Title));
        ShowEarlier(session, info, vibe.Chat);
        vibe.Chat.Starting(prompt);
        Show(session, vibe.View);
        _memoryTimer.Start();
        RefreshVibeState(vibe);
        OpenVibeAsync(vibe, login: false).Forget();
    }

    /// <summary>Ouvre la session Vibe (après connexion au compte si <paramref name="login"/>) et retient son identifiant.</summary>
    private async Task OpenVibeAsync(VibeSession vibe, bool login)
    {
        bool opened;
        try
        {
            opened = login ? await vibe.LoginAsync() : await vibe.OpenAsync();
        }
        catch (Exception exception) when (exception is Core.Providers.Acp.AcpException or IOException)
        {
            Log.Error($"Ouverture de la session Mistral \"{vibe.Session.Name}\" en échec", exception);
            if (FindVibe(vibe.Session) == vibe)
                _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance.Format("Mistral Vibe could not be started: {0}", exception.Message));
            return;
        }
        if (!opened || FindVibe(vibe.Session) != vibe)
            return;
        var session = vibe.Session;
        if (session.VibeSessionId != vibe.Agent.SessionId || session.NeverStarted)
        {
            session.VibeSessionId = vibe.Agent.SessionId;
            session.NeverStarted = false;
            _store.SaveSessions();
        }
        RefreshVibeState(vibe);
        SwitchOnReady(vibe);
    }

    /// <summary>
    /// État de la session Mistral vers la barre latérale et la barre de session : réponse finie pas encore vue tant que
    /// la session n'est pas sous les yeux de l'utilisateur.
    /// </summary>
    private void RefreshVibeState(VibeSession vibe)
    {
        if (FindVibe(vibe.Session) != vibe)
            return;
        var session = vibe.Session;
        var state = vibe.State;
        var seen = _shown == session && _host.Content == vibe.View && IsWindowActive();
        if (state == SessionState.Idle && session.State is SessionState.Running or SessionState.Finished && !seen)
            state = SessionState.Finished;
        if (state == SessionState.Running)
            session.NoteExchange(DateTimeOffset.Now);
        vibe.Controls.IsWorking = state == SessionState.Running;
        vibe.Controls.LastExchangeAt = session.LastExchangeAt;
        if (state == SessionState.Finished && session.State != SessionState.Finished)
            _sidebar.SetUnread(session, true);
        _sidebar.UpdateSessionState(session, state);
        _sidebar.UpdateSessionContext(session, vibe.Controls.ContextPercent);
    }

    /// <summary>vibe-acp arrêté (de lui-même ou par l'utilisateur) : le chat reste affiché et la saisie relance la session.</summary>
    private void EndVibe(VibeSession vibe)
    {
        if (!_vibe.Remove(vibe.Session.Id))
            return;
        vibe.Chat.End(text => Relaunch(vibe.Session, text));
        vibe.Dispose();
        if (vibe.Session.State == SessionState.Finished)
            _sidebar.SetUnread(vibe.Session, true);
        _sidebar.UpdateSessionState(vibe.Session, SessionState.Ended);
        UpdateBar();
        ShownSessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private VibeSession? DisplayedVibe =>
        _shown is { } session && FindVibe(session) is { } found && _host.Content == found.View ? found : null;
}
