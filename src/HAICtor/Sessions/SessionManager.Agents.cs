using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Rpc;

namespace HAICtor.Sessions;

/// <summary>Agent sans terminal que HAICtor sait piloter.</summary>
/// <param name="Name">Nom affiché.</param>
/// <param name="Executable">Chemin de son programme, null s'il n'est pas installé.</param>
/// <param name="Gate">Accès à l'agent, fermé pendant son installation ou sa mise à jour.</param>
/// <param name="ProcessIds">Ses processus sur le poste, lancés par HAICtor ou non.</param>
/// <param name="Threads">Copies de ses fils gardées par HAICtor.</param>
/// <param name="Create">Lance son programme pour une session.</param>
internal sealed record AgentKind(SessionProvider Provider, string Name, Func<string?> Executable, UpdateGate Gate,
    Func<IReadOnlyList<int>> ProcessIds, AgentThreads Threads, Func<AgentSessionSetup, AgentSession> Create);

/// <summary>Sessions des agents sans terminal (Mistral Vibe, Codex) : lancées, affichées et arrêtées à côté des sessions Claude Code.</summary>
internal sealed partial class SessionManager
{
    private readonly Dictionary<Guid, AgentSession> _agents = [];
    private readonly Dictionary<SessionProvider, AgentKind> _kinds = [];

    /// <summary>Toutes les sessions qui tournent, Claude puis les autres agents.</summary>
    public IReadOnlyList<IRunningSession> Running => [.. _active.Values, .. _agents.Values];

    /// <summary>Session qui tourne, quel que soit son agent.</summary>
    public IRunningSession? FindRunning(Session session) =>
        (IRunningSession?)Find(session) ?? FindAgent(session);

    private AgentSession? FindAgent(Session session) => _agents.GetValueOrDefault(session.Id);

    private AgentSession? DisplayedAgent =>
        _shown is { } session && FindAgent(session) is { } found && _host.Content == found.View ? found : null;

    private AgentKind KindOf(SessionProvider provider)
    {
        if (!_kinds.TryGetValue(provider, out var kind))
            _kinds[provider] = kind = provider switch
            {
                SessionProvider.Mistral => new AgentKind(provider, "Mistral Vibe", VibeAcp, VibeGate, VibeProcessIds,
                    new AgentThreads(_store.Paths.VibeThreadsDirectory), CreateVibe),
                SessionProvider.Codex => new AgentKind(provider, "Codex", CodexPath, CodexGate, CodexProcessIds,
                    new AgentThreads(_store.Paths.CodexThreadsDirectory), CreateCodex),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null),
            };
        return kind;
    }

    /// <summary>État d'un compte lu ou changé dans les Paramètres : jauges relues si elles ne sont pas connues, ou masquées.</summary>
    public void OnAccountRead(SessionProvider provider, bool connected)
    {
        if (provider == SessionProvider.Mistral)
            Follow(MistralPlan, MistralReading);
        else if (provider == SessionProvider.Codex)
            Follow(CodexPlan, CodexReading);

        void Follow<T>(PlanUsage<T> plan, BackgroundReading reading) where T : class
        {
            if (!connected)
                plan.Clear();
            else if (plan.Current is null)
                reading.RefreshAsync().Forget();
        }
    }

    /// <summary>
    /// Lance l'agent de la session et l'affiche : nouvelle conversation, ou reprise (historique redonné par l'agent) si
    /// elle a déjà tourné. <paramref name="prompt"/> part dès que la session est ouverte.
    /// </summary>
    private void StartAgent(Session session, string? prompt)
    {
        var kind = KindOf(session.Provider);
        void Refuse(string reason)
        {
            ShowHistory(session);
            _dialogs.ShowError(Localizer.Instance["Start"], reason);
        }
        if (kind.Executable() is not { } executable)
        {
            Refuse(Localizer.Instance.Format("{0} is not installed.", kind.Name));
            return;
        }
        if (kind.Gate.IsClosed)
        {
            Refuse(Localizer.Instance.Format("{0} is being updated. Start the session again once the update is finished.", kind.Name));
            return;
        }
        var info = _store.GetLaunchInfo(session);
        AgentSession agent;
        try
        {
            agent = kind.Create(new AgentSessionSetup(session, executable, info.WorkingDirectory, info.EnvironmentVariables,
                info.Options ?? new Core.Sessions.SessionOptions(), Palette, () => CreateShellSpec(info), _pastedImages, Dispatcher, kind.Threads));
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error($"Lancement de la session {kind.Name} \"{session.Name}\" en échec", exception);
            Refuse(StartFailure(kind, exception));
            return;
        }
        Log.Info($"Session {kind.Name} \"{session.Name}\" lancée");
        _agents.Add(session.Id, agent);
        agent.Exited += (_, _) => EndAgent(agent);
        agent.StateChanged += (_, _) => RefreshAgentState(agent);
        agent.ShellRequested += (_, _) => ShellRequested?.Invoke(this, null);
        agent.Controls.OptionsChanged += (_, _) => _store.SetLaunchOptions(session, agent.Controls.Options);
        WatchProviderSwitch(agent);
        agent.Controls.LoginRequested += (_, _) => OpenAgentAsync(agent, login: true).Forget();
        // Titre donné par l'agent : nom de la session s'il n'a pas été choisi, comme pour Claude.
        agent.Agent.Transcript.TitleChanged += (_, _) => Dispatcher.BeginInvoke(() => _store.ApplyTitle(session, agent.Agent.Transcript.Title));
        ShowEarlier(session, info, agent.Chat);
        agent.Chat.StopRequested += (_, _) => Stop(session);
        agent.Chat.Dictation.Cue += cue => DictationCue?.Invoke(this, cue);
        agent.Chat.Starting(prompt);
        Show(session, agent.View);
        // Après l'affichage, qui garde la saisie du chat arrêté remplacé : sauf si c'est le message qui lance la session.
        if (_drafts.Remove(session.Id, out var draft) && prompt is null)
            agent.Chat.SetDraft(draft);
        _memoryTimer.Start();
        _sleepTimer.Start();
        RefreshAgentState(agent);
        OpenAgentAsync(agent, login: false).Forget();
    }

    private static string StartFailure(AgentKind kind, Exception exception) =>
        Localizer.Instance.Format("{0} could not be started: {1}", kind.Name, exception.Message);

    /// <summary>Ouvre la session chez l'agent (après connexion au compte si <paramref name="login"/>) et retient son identifiant.</summary>
    private async Task OpenAgentAsync(AgentSession agent, bool login)
    {
        var session = agent.Session;
        bool opened;
        try
        {
            opened = login ? await agent.LoginAsync() : await agent.OpenAsync();
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            var kind = KindOf(session.Provider);
            Log.Error($"Ouverture de la session {kind.Name} \"{session.Name}\" en échec", exception);
            if (FindAgent(session) == agent)
                _dialogs.ShowError(Localizer.Instance["Start"], StartFailure(kind, exception));
            return;
        }
        if (!opened || FindAgent(session) != agent)
            return;
        if (session.AgentSessionId != agent.Agent.SessionId || session.NeverStarted)
        {
            session.AgentSessionId = agent.Agent.SessionId;
            session.NeverStarted = false;
            _store.SaveSessions();
        }
        RefreshAgentState(agent);
        SwitchOnReady(agent);
    }

    /// <summary>
    /// État de la session vers la barre latérale, la barre de session et les notifications : réponse finie pas encore
    /// vue tant que la session n'est pas sous les yeux de l'utilisateur, ou marquée non vue.
    /// </summary>
    private void RefreshAgentState(AgentSession agent)
    {
        if (FindAgent(agent.Session) != agent)
            return;
        var session = agent.Session;
        var state = agent.State;
        var seen = _shown == session && _host.Content == agent.View && IsWindowActive();
        if (state == SessionState.Idle && (session.Unread || session.State == SessionState.Running && !seen))
            state = SessionState.Finished;
        if (state == SessionState.Running)
            session.NoteExchange(DateTimeOffset.Now);
        agent.IdleSince = state is SessionState.Idle or SessionState.Finished ? agent.IdleSince ?? DateTimeOffset.Now : null;
        agent.Controls.IsWorking = state == SessionState.Running;
        agent.Controls.LastExchangeAt = session.LastExchangeAt;
        if (state == SessionState.Finished && session.State != SessionState.Finished)
            _sidebar.SetUnread(session, true);
        var turnEnded = session.State == SessionState.Running && state != SessionState.Running;
        _sidebar.UpdateSessionState(session, state);
        if (turnEnded && agent is CodexSession codex)
            Summarize(codex);
        _sidebar.UpdateSessionContext(session, agent.Controls.ContextPercent);
        ActivityChanged?.Invoke(this, agent);
    }

    /// <summary>Programme de l'agent arrêté (de lui-même ou par l'utilisateur) : le chat reste affiché et la saisie relance la session.</summary>
    private void EndAgent(AgentSession agent)
    {
        if (!_agents.Remove(agent.Session.Id))
            return;
        _summarizer?.Cancel(agent.Session.Id);
        agent.Chat.End(text => Relaunch(agent.Session, text));
        agent.Dispose();
        MarkEnded(agent.Session);
        UpdateBar();
        ShownSessionChanged?.Invoke(this, EventArgs.Empty);
    }
}
