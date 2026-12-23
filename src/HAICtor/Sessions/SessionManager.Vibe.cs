using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers;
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

    /// <summary>Relecture du forfait sans session Mistral ouverte.</summary>
    private static readonly TimeSpan MistralPlanInterval = TimeSpan.FromMinutes(15);

    private System.Windows.Threading.DispatcherTimer? _mistralPlanTimer;
    private bool _readingMistralPlan;

    /// <summary>
    /// Jauge du forfait Mistral tenue à jour dès le démarrage, sans attendre une session Mistral : lue tout de suite, puis
    /// toutes les <see cref="MistralPlanInterval"/> tant qu'aucune session Mistral ne la relit elle-même.
    /// </summary>
    public void WatchMistralPlan()
    {
        if (_mistralPlanTimer is not null)
            return;
        _mistralPlanTimer = new System.Windows.Threading.DispatcherTimer(MistralPlanInterval,
            System.Windows.Threading.DispatcherPriority.Background, (_, _) => RefreshMistralPlanAsync().Forget(), Dispatcher);
        _mistralPlanTimer.Start();
        RefreshMistralPlanAsync().Forget();
    }

    /// <summary>
    /// Forfait relu par un vibe-acp lancé pour l'occasion (compte connecté ou déconnecté depuis les Paramètres compris) ;
    /// rien si Vibe n'est pas installé ou si une session Mistral tourne.
    /// </summary>
    public async Task RefreshMistralPlanAsync()
    {
        if (ExternalTools.Shared.VibeAcp is null || _vibe.Count > 0 || _readingMistralPlan)
            return;
        _readingMistralPlan = true;
        try
        {
            var usage = await Accounts.VibeAuth.GetPlanUsageAsync();
            if (_vibe.Count > 0)
                return;
            SetMistralPlan(usage);
        }
        catch (Exception exception) when (exception is Core.Providers.Rpc.RpcException or IOException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            // Hors ligne ou Vibe en échec : dernière jauge gardée.
            Log.Info($"Forfait Mistral non lu ({exception.Message})");
        }
        finally
        {
            _readingMistralPlan = false;
        }
    }

    /// <summary>
    /// Quota relu. Une lecture sans résultat (réponse de /usage non reconnue, compte vu non connecté) garde la dernière
    /// valeur : seule la déconnexion du compte (<see cref="ClearMistralPlan"/>) masque la jauge.
    /// </summary>
    private void SetMistralPlan(VibePlanUsage? usage)
    {
        if (usage is null)
        {
            Log.Info("Forfait Mistral non lu (réponse de /usage non reconnue ou compte vu non connecté) : dernière valeur gardée");
            return;
        }
        MistralPlanUsage = usage;
        MistralPlanUsageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Compte Mistral déconnecté : jauge du forfait masquée.</summary>
    public void ClearMistralPlan()
    {
        MistralPlanUsage = null;
        MistralPlanUsageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Toutes les sessions qui tournent, Claude puis Mistral.</summary>
    public IReadOnlyList<IRunningSession> Running => [.. _active.Values, .. _vibe.Values];

    /// <summary>Session qui tourne, quel que soit son agent.</summary>
    public IRunningSession? FindRunning(Session session) =>
        (IRunningSession?)Find(session) ?? FindVibe(session);

    private VibeSession? FindVibe(Session session) => _vibe.GetValueOrDefault(session.Id);

    /// <summary>Copies des fils Mistral gardées par HAICtor.</summary>
    private AgentThreads VibeThreads => _vibeThreads ??= new AgentThreads(_store.Paths.VibeThreadsDirectory);

    private AgentThreads? _vibeThreads;

    /// <summary>Chemin de vibe-acp, null si Mistral Vibe n'est pas installé ; remplaçable pour les tests.</summary>
    internal Func<string?> VibeAcp { get; init; } = () => ExternalTools.Shared.VibeAcp;

    /// <summary>
    /// Lance vibe-acp pour la session et l'affiche : nouvelle session Vibe, ou reprise (historique rejoué) si elle a déjà
    /// tourné. <paramref name="prompt"/> part dès que la session est ouverte.
    /// </summary>
    private void StartVibe(Session session, string? prompt)
    {
        if (VibeAcp() is not { } executable)
        {
            ShowHistory(session);
            _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance["Mistral Vibe is not installed."]);
            return;
        }
        if (VibeGate.IsClosed)
        {
            ShowHistory(session);
            _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance["Mistral Vibe is being updated. Start the session again once the update is finished."]);
            return;
        }
        var info = _store.GetLaunchInfo(session);
        VibeSession vibe;
        try
        {
            vibe = new VibeSession(session, executable, info.WorkingDirectory, info.EnvironmentVariables,
                info.Options ?? new Core.Sessions.SessionOptions(), Palette, () => CreateShellSpec(info), _pastedImages, Dispatcher,
                VibeThreads) { Suggests = MistralSuggestion };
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
        vibe.Exited += (_, _) => EndVibe(vibe);
        vibe.StateChanged += (_, _) => RefreshVibeState(vibe);
        vibe.ShellRequested += (_, _) => ShellRequested?.Invoke(this, null);
        vibe.PlanUsageChanged += (_, usage) =>
        {
            SetMistralPlan(usage);
            // Relu à l'ouverture et après chaque tour : les jetons du tour sont à indexer.
            ResponseFinished?.Invoke(this, EventArgs.Empty);
        };
        vibe.Controls.OptionsChanged += (_, _) => _store.SetLaunchOptions(session, vibe.Controls.Options);
        WatchProviderSwitch(vibe);
        vibe.Controls.LoginRequested += (_, _) => OpenVibeAsync(vibe, login: true).Forget();
        // Titre donné par Vibe : nom de la session s'il n'a pas été choisi, comme pour Claude.
        vibe.Agent.Transcript.TitleChanged += (_, _) => Dispatcher.BeginInvoke(() => _store.ApplyTitle(session, vibe.Agent.Transcript.Title));
        ShowEarlier(session, info, vibe.Chat);
        vibe.Chat.StopRequested += (_, _) => Stop(session);
        vibe.Chat.Dictation.Cue += cue => DictationCue?.Invoke(this, cue);
        vibe.Chat.Starting(prompt);
        Show(session, vibe.View);
        // Après l'affichage, qui garde la saisie du chat arrêté remplacé : sauf si c'est le message qui lance la session.
        if (_drafts.Remove(session.Id, out var draft) && prompt is null)
            vibe.Chat.SetDraft(draft);
        _memoryTimer.Start();
        _sleepTimer.Start();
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
        catch (Exception exception) when (exception is Core.Providers.Rpc.RpcException or IOException)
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
    /// État de la session Mistral vers la barre latérale, la barre de session et les notifications : réponse finie pas
    /// encore vue tant que la session n'est pas sous les yeux de l'utilisateur, ou marquée non vue.
    /// </summary>
    private void RefreshVibeState(VibeSession vibe)
    {
        if (FindVibe(vibe.Session) != vibe)
            return;
        var session = vibe.Session;
        var state = vibe.State;
        var seen = _shown == session && _host.Content == vibe.View && IsWindowActive();
        if (state == SessionState.Idle && (session.Unread || session.State == SessionState.Running && !seen))
            state = SessionState.Finished;
        if (state == SessionState.Running)
            session.NoteExchange(DateTimeOffset.Now);
        vibe.IdleSince = state is SessionState.Idle or SessionState.Finished ? vibe.IdleSince ?? DateTimeOffset.Now : null;
        vibe.Controls.IsWorking = state == SessionState.Running;
        vibe.Controls.LastExchangeAt = session.LastExchangeAt;
        if (state == SessionState.Finished && session.State != SessionState.Finished)
            _sidebar.SetUnread(session, true);
        _sidebar.UpdateSessionState(session, state);
        _sidebar.UpdateSessionContext(session, vibe.Controls.ContextPercent);
        ActivityChanged?.Invoke(this, vibe);
    }

    /// <summary>vibe-acp arrêté (de lui-même ou par l'utilisateur) : le chat reste affiché et la saisie relance la session.</summary>
    private void EndVibe(VibeSession vibe)
    {
        if (!_vibe.Remove(vibe.Session.Id))
            return;
        vibe.Chat.End(text => Relaunch(vibe.Session, text));
        vibe.Dispose();
        MarkEnded(vibe.Session);
        UpdateBar();
        ShownSessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private VibeSession? DisplayedVibe =>
        _shown is { } session && FindVibe(session) is { } found && _host.Content == found.View ? found : null;
}
