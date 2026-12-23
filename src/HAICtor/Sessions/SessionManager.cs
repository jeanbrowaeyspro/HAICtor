using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HAICtor.Accounts;
using HAICtor.Chat;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;
using HAICtor.Dialogs;
using HAICtor.Terminal.Claude;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;
using HAICtor.Theming;

namespace HAICtor.Sessions;

/// <summary>
/// Sessions actives de la zone centrale : lance, reprend et arrête Claude Code à la demande de la barre latérale,
/// affiche le chat de la session sélectionnée (gardé en mémoire d'une sélection à l'autre), remonte l'état et
/// la mémoire de chaque session, fait suivre le thème au terminal. Une session qui ne tourne pas affiche son
/// historique, et le premier message saisi la relance. <see cref="Dispose"/> arrête tous les processus.
/// </summary>
internal sealed partial class SessionManager : IDisposable
{
    private static readonly TimeSpan MemoryRefreshInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SleepCheckInterval = TimeSpan.FromMinutes(1);

    private readonly ContentControl _host;
    private readonly object _placeholder;
    private readonly WorkspaceStore _store;
    private readonly SidebarViewModel _sidebar;
    private readonly ThemeManager _theme;
    private readonly IDialogs _dialogs;
    private readonly Func<SessionLaunchInfo, TerminalLaunchSpec> _createSpec;
    private readonly string? _projectsRoot;
    private readonly Dictionary<Guid, ActiveSession> _active = [];
    private readonly DispatcherTimer _memoryTimer;
    private readonly DispatcherTimer _sleepTimer;
    private readonly PastedImageFolder _pastedImages;
    private Session? _shown;

    /// <summary>Historique affiché d'une session qui ne tourne pas, null sinon.</summary>
    private SessionHistory? _history;

    /// <summary>
    /// Saisies non envoyées des sessions qui ne tournent pas, gardées quand on en affiche une autre : leur chat est
    /// recréé à chaque affichage. En mémoire, oubliées à la fermeture de HAICtor sauf pour une mise à jour
    /// (<see cref="KeepForRestart"/>).
    /// </summary>
    private readonly Dictionary<Guid, string> _drafts = [];

    /// <param name="host">Zone centrale ; son contenu initial est affiché quand aucune session n'est sélectionnée.</param>
    /// <param name="createSpec">
    /// Commande lancée pour une session ; par défaut Claude Code (<see cref="ClaudeSpec"/>) avec les réglages de HAICtor
    /// (<see cref="ClaudeSessionSettings"/>). Les variables du relais s'y ajoutent dans tous les cas.
    /// </param>
    /// <param name="projectsRoot">Dossier des fichiers .jsonl de Claude Code ; par défaut celui de la session (<see cref="TranscriptLocator.ProjectsRoot"/>).</param>
    public SessionManager(
        ContentControl host,
        WorkspaceStore store,
        SidebarViewModel sidebar,
        ThemeManager theme,
        IDialogs dialogs,
        Func<SessionLaunchInfo, TerminalLaunchSpec>? createSpec = null,
        string? projectsRoot = null)
    {
        _host = host;
        _placeholder = host.Content;
        _store = store;
        _sidebar = sidebar;
        _theme = theme;
        _dialogs = dialogs;
        Moves = new SessionMoves(this, store, sidebar, dialogs);
        Plugins = new SessionPluginReloads(this);
        _createSpec = createSpec ?? (info => ClaudeSpec(info, ClaudeSessionSettings.Prepare(
            store.Paths.ClaudeSettingsFile, Path.Combine(AppContext.BaseDirectory, RelayFiles.ExecutableName),
            DictationLanguage())));
        _projectsRoot = projectsRoot;
        IsWindowActive = () => System.Windows.Window.GetWindow(host) is { IsActive: true } window
            && window.WindowState != System.Windows.WindowState.Minimized;
        _memoryTimer = new DispatcherTimer(MemoryRefreshInterval, DispatcherPriority.Background, (_, _) => RefreshMemory(), host.Dispatcher);
        _memoryTimer.Stop();
        _sleepTimer = new DispatcherTimer(SleepCheckInterval, DispatcherPriority.Background, (_, _) =>
        {
            SleepIdleSessions();
            TrimIdleSessions();
        }, host.Dispatcher);
        _sleepTimer.Stop();
        _sidebar.SessionSelected += OnSessionSelected;
        _sidebar.PropertyChanged += OnSidebarChanged;
        _sidebar.SessionStartRequested += OnStartRequested;
        _sidebar.SessionStartWithPromptRequested += OnStartWithPromptRequested;
        _sidebar.SessionStopRequested += OnStopRequested;
        _sidebar.SessionUnreadChanged += OnUnreadChanged;
        _sidebar.SessionMoveRequested += OnMoveRequested;
        _sidebar.ProjectFolderChangeRequested += OnFolderChangeRequested;
        _sidebar.EnvironmentMoveRequested += OnEnvironmentMoveRequested;
        _theme.Changed += OnThemeChanged;
        _store.SessionRenamed += OnSessionRenamed;
        _store.SessionArchivedChanged += OnCodexArchivedChanged;
        _store.SessionsDeleted += OnSessionsDeleted;
        if (StatusFile.Latest(store.Paths.RelayDirectory) is { } latest)
            Usage.Update(latest);
        store.CleanUpRelay(id => _active.ContainsKey(id));
        _pastedImages = new PastedImageFolder(store.Paths.PastedImagesDirectory);
        _pastedImages.CleanUp(DateTime.Now);
        RefreshTitles();
        FillLastExchanges();
    }

    /// <summary>
    /// Heure du dernier échange des sessions qui ne l'ont pas encore (sessions d'avant cette donnée, sessions de
    /// l'application Claude) : dernière ligne horodatée de leur fichier .jsonl, lue en arrière-plan.
    /// </summary>
    private void FillLastExchanges() =>
        ReadTranscriptsInBackground(s => s.LastExchangeAt is null && !s.NeverStarted, files =>
        {
            var found = files.Select(f => (f.Session, At: ExternalSessionDetector.LastTimestamp(f.Path)))
                .Where(f => f.At is not null).ToList();
            if (found.Count == 0)
                return;
            _host.Dispatcher.BeginInvoke(() =>
            {
                if (found.Count(f => f.Session.NoteExchange(f.At)) > 0)
                    _store.SaveSessions();
            });
        });

    /// <summary>
    /// Fichier .jsonl de chaque session retenue par <paramref name="filter"/> dont l'environnement existe, passé à
    /// <paramref name="read"/> hors du fil de l'interface.
    /// </summary>
    private void ReadTranscriptsInBackground(Func<Session, bool> filter, Action<List<(Session Session, string Path)>> read)
    {
        var sessions = new List<(Session Session, SessionLaunchInfo Info)>();
        foreach (var session in _store.Sessions.Where(filter))
        {
            if (TryGetLaunchInfo(session) is { } info)
                sessions.Add((session, info));
        }
        if (sessions.Count > 0)
            Task.Run(() => read([.. sessions.Select(s => (s.Session, TranscriptPath(s.Info)))])).Forget();
    }

    /// <summary>
    /// Limites d'utilisation du compte : service d'utilisation du compte (interrogé par la fenêtre principale), et en
    /// secours la dernière barre d'état lue, toutes sessions confondues.
    /// </summary>
    public UsageTracker Usage { get; } = new();

    /// <summary>Une session a fini une réponse (hook Stop) : les limites du compte peuvent être relues.</summary>
    public event EventHandler? ResponseFinished;

    /// <summary>Barre sous le terminal : choix et contexte de la session affichée, si elle tourne.</summary>
    public SessionBarViewModel Bar { get; } = new();

    /// <summary>Sessions dont Claude Code tourne.</summary>
    public IReadOnlyCollection<ActiveSession> Active => _active.Values;

    public ActiveSession? Find(Session session) => _active.GetValueOrDefault(session.Id);

    /// <summary>Session affichée dans la zone centrale, si son agent y tourne.</summary>
    public IRunningSession? ShownSession => _shown is null ? null : FindRunning(_shown);

    /// <summary>La session affichée a changé, ou elle s'est arrêtée.</summary>
    public event EventHandler? ShownSessionChanged;

    /// <summary>
    /// La session affichée a changé, ou son fichier .jsonl a été relu : état lu et chemin du fichier, null tant
    /// qu'il n'est pas connu. Session arrêtée : fichier lu par son historique, sous-agents en cours arrêtés
    /// (<see cref="TranscriptSnapshot.Ended"/>).
    /// </summary>
    public event EventHandler<ShownTranscript?>? ShownTranscriptChanged;

    /// <summary>
    /// Commande de Claude Code : nouvelle session avec l'identifiant enregistré par HAICtor, ou reprise, avec le mode
    /// de permission, le modèle et l'effort de la session (<see cref="WorkspaceStore.GetLaunchInfo"/>).
    /// </summary>
    /// <param name="settings">Fichier de réglages passé par --settings, aucun si null.</param>
    public static TerminalLaunchSpec ClaudeSpec(SessionLaunchInfo info, string? settings = null)
    {
        var options = info.Options ?? new SessionOptions();
        var builder = new ClaudeCommandBuilder
        {
            // Chemin complet : trouvé hors du PATH, son dossier est aussi ajouté à celui que la session hérite.
            Executable = ExternalTools.Shared.Claude ?? "claude",
            WorkingDirectory = info.WorkingDirectory,
            RemoteControl = info.RemoteControl,
            // Mode manuel (valeur par défaut de HAICtor) : pas d'option, Claude Code garde le defaultMode de ses réglages.
            PermissionMode = options.PermissionMode == PermissionMode.Manual ? null : PermissionModes.CliName(options.PermissionMode),
            Model = ModelCatalog.ClaudeArgument(options.Model),
            Effort = options.Effort,
            Settings = settings,
            Environment = info.EnvironmentVariables.ToDictionary(pair => pair.Key, pair => (string?)pair.Value),
        };
        return info.Resume ? builder.Resume(info.ClaudeSessionId.ToString()) : builder.NewSession(info.ClaudeSessionId);
    }

    /// <summary>Lance (ou reprend) la session et affiche son terminal ; affiche seulement si elle tourne déjà.</summary>
    public void Start(Session session) => Start(session, null);

    /// <param name="prompt">Message envoyé à Claude Code dès qu'il accepte la saisie (<see cref="SendWhenReady"/>).</param>
    /// <param name="justStopped">
    /// Claude Code de la session arrêté à l'instant par HAICtor (bascule d'un compactage) : son processus peut encore
    /// être listé, la session n'est pas cherchée ailleurs.
    /// </param>
    internal void Start(Session session, string? prompt, bool justStopped = false)
    {
        if (FindRunning(session) is { } running)
        {
            Show(session, running.View);
            return;
        }
        // Historique en cours de déplacement : la session se lance une fois qu'il est arrivé.
        if (Moves.IsMoving(session))
            return;
        // Nouvelle session : son agent est celui du modèle retenu pour elle.
        if (session.NeverStarted)
            _store.SetProvider(session, ModelCatalog.ProviderOf(_store.ChosenOptionsOf(session).Model));
        // Session arrêtée passée à un modèle de l'autre fournisseur : son agent résume d'abord la conversation.
        else if (OtherProviderModel(session) is { } model)
        {
            _switchOnReady[session.Id] = (model, prompt);
            prompt = null;
        }
        if (session.Provider != SessionProvider.Claude)
        {
            StartAgent(session, prompt);
            return;
        }

        using var timing = Log.Time("Lancement d'une session Claude");
        var info = _store.GetLaunchInfo(session);
        var transcript = TranscriptPath(info);
        // Lancée puis fermée avant le premier échange : Claude Code n'a écrit aucun fichier .jsonl et --resume
        // s'arrêterait aussitôt ("No conversation found") ; elle repart en nouvelle session sous le même identifiant.
        if (info.Resume && !File.Exists(transcript))
            info = info with { Resume = false };
        // Une même session ne tourne jamais à deux endroits : les deux écriraient dans le même fichier .jsonl.
        if (info.Resume && !justStopped && ExternalSessions.IsRunningElsewhere(info.ClaudeSessionId, transcript, session.LastActiveAt))
        {
            _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance.Format(
                "\"{0}\" is already open in the Claude app or in another terminal. Close it there, then open it again here.", session.Name));
            return;
        }
        ActiveSession? active = null;
        string relayFolder;
        try
        {
            relayFolder = PrepareRelayFolder(session);
            active = new ActiveSession(session, WithRelay(_createSpec(info), session), Palette, info.WorkingDirectory,
                info.Options, ProjectsRootOf(info), () => CreateShellSpec(info), _pastedImages, new PermissionDecisionLog(relayFolder));
            // Affiché avant le lancement : la pseudo-console démarre à la taille réelle de la zone centrale.
            Show(session, active.View);
            _host.UpdateLayout();
            active.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"Lancement de la session \"{session.Name}\" en échec", exception);
            active?.Dispose();
            ShowHistory(session);
            _dialogs.ShowError(Localizer.Instance["Start"], Localizer.Instance.Format("The agent could not be started: {0}", exception.Message));
            return;
        }

        // Saisie gardée pendant l'arrêt : elle passe dans le chat lancé, sauf si c'est le message qui le lance.
        if (_drafts.Remove(session.Id, out var draft) && prompt is null)
            active.Chat.SetDraft(draft);

        // Choix du lancement gardés par la session : sa reprise les retrouve, même si le réglage général change.
        _store.SetSessionOptions(session, active.Controls.Options);
        active.Activity = new SessionActivity
        {
            StartedAt = DateTimeOffset.Now,
            AutoCompactWindows = ClaudeSettings.AutoCompactWindows(Path.GetDirectoryName(ProjectsRootOf(info))!, info.WorkingDirectory),
        };
        active.Exited += OnExited;
        active.Chat.Dictation.Cue += cue => DictationCue?.Invoke(this, cue);
        active.InputReadyChanged += (_, _) => SendWhenReady(active);
        active.ScreenChanged += (_, screen) => ApplyActivity(active, active.Activity.WithScreen(screen, DateTimeOffset.Now));
        active.PromptSent += (_, _) =>
        {
            active.Activity = active.Activity with { PromptSentAt = DateTimeOffset.Now };
            _sidebar.SetUnread(session, false);
            RefreshState(active);
        };
        active.ShellRequested += (_, _) => ShellRequested?.Invoke(this, active);
        CheckDictationAccountAsync(active, info.EnvironmentVariables).Forget();
        active.Controls.MoveNowRequested += async (_, _) => await Moves.MoveNowAsync(active);
        if (session.PendingMoveFrom is not null)
            Moves.ShowPendingMove(active);
        active.Controls.OptionsChanged += (_, _) => _store.SetLaunchOptions(session, active.Controls.Options);
        WatchProviderSwitch(active);
        if (_switchOnReady.ContainsKey(session.Id))
            WhenInputReady(active, () => SwitchOnReady(active));
        active.Controls.Compaction = CreateCompaction(active, info);
        active.Source = () => SourceOf(active, info);
        active.Chat.SideQuestions = new SideQuestions(BackgroundClaude, active.Source);
        active.ConfigDirectory = Path.GetDirectoryName(ProjectsRootOf(info));
        active.Chat.EditRules = rule => PermissionsEditor.Edit(_dialogs, active.ConfigDirectory!, info.WorkingDirectory, rule);
        Plugins.Watch(active);
        active.Controls.LoginRequested += (_, _) =>
        {
            if (ShowLogin(info.EnvironmentVariables))
                active.Controls.ReportLoggedIn(DateTimeOffset.Now);
        };
        _active.Add(session.Id, active);
        ShowEarlier(session, info, active.Chat);
        active.Chat.StopRequested += (_, _) => Stop(session);
        active.Chat.Starting(prompt);
        // Message saisi pendant le démarrage, ou parti : la pastille suit.
        active.Chat.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatViewModel.IsStarting) && Find(active.Session) == active)
                RefreshState(active);
        };
        UpdateBar();
        ShownSessionChanged?.Invoke(this, EventArgs.Empty);
        _memoryTimer.Start();
        _sleepTimer.Start();
        RefreshState(active);
        WatchTranscript(active, info);
        WatchRelay(active, relayFolder);
    }

    /// <summary>
    /// Dossier où HAICtor.Relay écrit l'activité de la session, vidé de celle d'un lancement précédent :
    /// l'état d'une reprise ne part que de ce qu'elle reçoit.
    /// </summary>
    private string PrepareRelayFolder(Session session)
    {
        var folder = RelayFolder(session);
        Directory.CreateDirectory(folder);
        File.Delete(Path.Combine(folder, RelayFiles.EventsFileName));
        File.Delete(Path.Combine(folder, RelayFiles.StatusFileName));
        new PermissionRequests(folder).Clear();
        return folder;
    }

    /// <summary>Réponses données dans le chat aux demandes d'autorisation de la session, dans son dossier du relais.</summary>
    private PermissionDecisionLog DecisionLog(Session session) => new(RelayFolder(session));

    /// <summary>Dossier où HAICtor.Relay écrit l'activité de la session.</summary>
    private string RelayFolder(Session session) => RelayFiles.SessionFolder(_store.Paths.RelayDirectory, RelayFiles.Key(session.Id))!;

    /// <summary>Variables lues par HAICtor.Relay : session et dossier racine des fichiers d'état.</summary>
    private TerminalLaunchSpec WithRelay(TerminalLaunchSpec spec, Session session)
    {
        var environment = spec.Environment is null ? new Dictionary<string, string?>() : new Dictionary<string, string?>(spec.Environment);
        environment[RelayFiles.SessionVariable] = RelayFiles.Key(session.Id);
        environment[RelayFiles.RootVariable] = _store.Paths.RelayDirectory;
        return spec with { Environment = environment };
    }

    /// <summary>Suit les hooks et la barre d'état de la session, écrits par HAICtor.Relay.</summary>
    private void WatchRelay(ActiveSession active, string folder)
    {
        var monitor = new RelayMonitor(folder);
        monitor.Changed += (_, snapshot) => _host.Dispatcher.BeginInvoke(() => ApplyRelay(active, snapshot));
        active.WatchRelay(monitor);
    }

    /// <summary>Suit le fichier .jsonl de la session : son état (en cours, en attente de réponse) et son contexte.</summary>
    private void WatchTranscript(ActiveSession active, SessionLaunchInfo info)
    {
        var monitor = ChatTranscript(active.Session, info, active.Chat);
        monitor.Changed += (_, snapshot) => _host.Dispatcher.BeginInvoke(() =>
        {
            // Lecture d'un fichier abandonné depuis (/clear) : sans effet.
            if (active.Transcript == monitor)
                ApplyTranscript(active, snapshot);
        });
        active.WatchTranscript(monitor);
    }

    /// <summary>
    /// /clear : Claude Code continue dans un nouveau fichier .jsonl sous un nouvel identifiant. La session le retient
    /// (reprise, historique, compactage), le chat repart vide et suit le nouveau fichier.
    /// </summary>
    private void FollowClear(ActiveSession active, Guid claudeSessionId)
    {
        _store.SetClaudeSessionId(active.Session, claudeSessionId);
        active.Chat.Apply([], restarted: true);
        WatchTranscript(active, _store.GetLaunchInfo(active.Session));
    }

    /// <summary>
    /// Suivi du fichier .jsonl de la session, à lancer, dont les lignes remplissent le chat (les listes "/" et "@" de
    /// sa saisie viennent du projet et du dossier de config de la session) ; le titre que Claude
    /// donne à la session devient son nom, s'il n'a pas été choisi (<see cref="WorkspaceStore.ApplyTitle"/>).
    /// </summary>
    private TranscriptMonitor ChatTranscript(Session session, SessionLaunchInfo info, ChatViewModel chat)
    {
        var monitor = new TranscriptMonitor(ProjectsRootOf(info), info.WorkingDirectory, info.ClaudeSessionId);
        chat.Input.SetProject(info.WorkingDirectory, Path.GetDirectoryName(ProjectsRootOf(info))!);
        // Lignes découpées hors du fil de l'interface, puis ajoutées au chat.
        monitor.LinesRead += (_, read) =>
        {
            var entries = read.Lines.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList();
            _host.Dispatcher.BeginInvoke(() => chat.Apply(entries, read.Restarted));
        };
        monitor.Changed += (_, snapshot) => _host.Dispatcher.BeginInvoke(() => _store.ApplyTitle(session, snapshot.Title));
        chat.Duplicate = until => Duplicate(session, info, until);
        return monitor;
    }

    /// <summary>
    /// "Dupliquer ici" : copie du .jsonl coupée avant la ligne <paramref name="until"/> (entière sans elle), reprise
    /// dans une nouvelle session rangée sous celle d'origine, qui continue sans être touchée.
    /// </summary>
    private void Duplicate(Session session, SessionLaunchInfo info, string? until)
    {
        var copyId = Guid.NewGuid();
        try
        {
            TranscriptCopy.Duplicate(TranscriptPath(info), info.ClaudeSessionId, copyId, until);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Localizer.Instance["Duplicate here"], exception.Message);
            return;
        }
        _sidebar.StartDuplicate(session, copyId.ToString());
    }

    /// <summary>
    /// Démarrage : les sessions dont le nom n'a pas été choisi prennent le titre de leur fichier .jsonl, lu hors du
    /// fil de l'interface (fin du fichier seulement, sauf pour le premier message).
    /// </summary>
    private void RefreshTitles() =>
        ReadTranscriptsInBackground(s => !s.NameChosen && !s.NeverStarted && s.Provider == SessionProvider.Claude, files =>
        {
            foreach (var (session, path) in files)
            {
                if (TranscriptTitle.Read(path) is { } title)
                    _host.Dispatcher.BeginInvoke(() => _store.ApplyTitle(session, title));
            }
        });

    /// <summary>
    /// Nom choisi dans HAICtor transmis à Claude Code, pour que l'application Claude et sa liste /resume l'affichent :
    /// commande /rename pour une session qui tourne, ligne custom-title ajoutée à son fichier .jsonl sinon (comme
    /// /rename), sauf si elle est ouverte ailleurs. Rien pour une session jamais lancée, qui n'a pas encore de fichier.
    /// </summary>
    private void OnSessionRenamed(object? sender, SessionRename rename)
    {
        if (!rename.Chosen)
            return;
        if (rename.Session.Provider == SessionProvider.Codex)
        {
            TellCodexAsync(rename.Session, "nom", (client, thread) => client.RenameAsync(thread, rename.Session.Name)).Forget();
            return;
        }
        if (Find(rename.Session) is { } active)
            RenameWhenReady(active);
        else if (TryGetLaunchInfo(rename.Session) is { } info
                 && TranscriptPath(info) is var path && File.Exists(path)
                 && !ExternalSessions.IsRunningElsewhere(info.ClaudeSessionId, path, rename.Session.LastActiveAt))
            TranscriptTitle.Append(path, info.ClaudeSessionId, rename.Session.Name);
    }

    /// <summary>Action faite dès que Claude Code lit le clavier.</summary>
    private static void WhenInputReady(ActiveSession active, Action action)
    {
        if (active.IsInputReady)
        {
            action();
            return;
        }
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (!active.IsInputReady)
                return;
            active.InputReadyChanged -= handler;
            action();
        };
        active.InputReadyChanged += handler;
    }

    /// <summary>Commande /rename envoyée avec le nom de la session dès que Claude Code lit le clavier.</summary>
    private static void RenameWhenReady(ActiveSession active) =>
        WhenInputReady(active, () => active.Controls.SendCommand(TranscriptTitle.RenameCommand(active.Session.Name)));

    /// <summary>Lancement de la session, null si son environnement est introuvable.</summary>
    internal SessionLaunchInfo? TryGetLaunchInfo(Session session)
    {
        try
        {
            return _store.GetLaunchInfo(session);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Conversations d'avant la conversation en cours, en tête du chat, la plus récente en premier : les parties menées
    /// par l'autre agent (fil Claude lu dans son .jsonl, celui d'un autre agent dans sa copie), puis celles d'avant les compactages
    /// des versions précédentes (aucune ligne pour un fichier disparu).
    /// </summary>
    private void ShowEarlier(Session session, SessionLaunchInfo info, ChatViewModel chat)
    {
        var root = ProjectsRootOf(info);
        Func<IReadOnlyList<TranscriptEntry>> Claude(Guid id) =>
            () => TranscriptEntries.ReadFile(TranscriptLocator.Locate(root, info.WorkingDirectory, id));
        var parts = session.Parts.Where(part => !IsCurrentPart(session, part))
            .Select(part => part.Provider != SessionProvider.Claude ? () => KindOf(part.Provider).Threads.Read(part.Id)
                : Guid.TryParse(part.Id, out var id) ? Claude(id)
                : null)
            .OfType<Func<IReadOnlyList<TranscriptEntry>>>();
        var conversations = parts.Reverse().Concat(session.EarlierClaudeSessionIds.AsEnumerable().Reverse().Select(Claude)).ToList();
        if (conversations.Count > 0)
            chat.SetEarlierAsync(conversations).Forget();
    }

    /// <summary>Partie menée par l'agent en cours, affichée comme conversation en cours.</summary>
    private static bool IsCurrentPart(Session session, SessionPart part) => part.Provider == session.Provider
        && part.Id == (session.Provider == SessionProvider.Claude ? session.ClaudeSessionId.ToString() : session.AgentSessionId);

    /// <summary>Fichier .jsonl de la session (qui n'existe pas forcément).</summary>
    internal string TranscriptPath(SessionLaunchInfo info) =>
        TranscriptLocator.Locate(ProjectsRootOf(info), info.WorkingDirectory, info.ClaudeSessionId);

    /// <summary>
    /// Lecture du fil de la conversation en cours (copie gardée par HAICtor, ou .jsonl Claude), à lancer hors du fil de
    /// l'interface : fil vide si la session n'a pas de copie ou si son environnement est introuvable.
    /// </summary>
    internal Func<IReadOnlyList<TranscriptEntry>> CurrentEntries(Session session)
    {
        if (session.Provider != SessionProvider.Claude)
        {
            var threads = KindOf(session.Provider).Threads;
            return session.AgentSessionId is { Length: > 0 } id ? () => threads.Read(id) : () => [];
        }
        return TryGetLaunchInfo(session) is { } info && TranscriptPath(info) is var path
            ? () => TranscriptEntries.ReadFile(path)
            : () => [];
    }

    /// <summary>
    /// Affiche l'historique d'une session qui ne tourne pas, lu dans son fichier .jsonl : chat vide s'il n'existe
    /// pas encore. Le message saisi relance la session (<see cref="Relaunch"/>).
    /// </summary>
    private void ShowHistory(Session session)
    {
        var history = new SessionHistory(session, text => Relaunch(session, text), _pastedImages, DecisionLog(session));
        // Environnement de la session introuvable, ou historique en cours de déplacement : chat vide.
        if (session.Provider != SessionProvider.Claude && TryGetLaunchInfo(session) is { } agentInfo)
        {
            // Copie du fil gardée par HAICtor, sans relancer l'agent.
            if (session.AgentSessionId is { } id)
            {
                var threads = KindOf(session.Provider).Threads;
                history.Chat.Apply(threads.Read(id), restarted: false);
                if (session.Provider == SessionProvider.Codex && !threads.Exists(id))
                    ReadCodexThreadAsync(session, id).Forget();
            }
            history.Chat.Input.SetProject(agentInfo.WorkingDirectory, TranscriptLocator.ConfigDirectory());
            ShowEarlier(session, agentInfo, history.Chat);
        }
        else if (!Moves.IsMoving(session) && TryGetLaunchInfo(session) is { } info)
        {
            var monitor = ChatTranscript(session, info, history.Chat);
            // Volet des sous-agents et contexte de la barre : remplis aussi pour une session arrêtée.
            monitor.Changed += (_, snapshot) => _host.Dispatcher.BeginInvoke(() =>
            {
                if (_history != history)
                    return;
                if (_stopped is { } stopped)
                    stopped.ContextPercent = snapshot.ContextPercent;
                ShownTranscriptChanged?.Invoke(this, new ShownTranscript(snapshot.Ended(), monitor.TranscriptPath));
            });
            history.WatchTranscript(monitor);
            ShowEarlier(session, info, history.Chat);
        }
        Show(session, history.View);
        _history = history;
        if (_drafts.Remove(session.Id, out var draft))
            history.Chat.SetDraft(draft);
    }

    /// <summary>
    /// Barre d'une session arrêtée : ses choix de lancement, modifiables pour le prochain lancement, et son dernier
    /// échange.
    /// </summary>
    private SessionControls StoppedControls(Session session)
    {
        var controls = SessionControls.Stopped(_store.ChosenOptionsOf(session), session.Provider);
        controls.LastExchangeAt = session.LastExchangeAt;
        controls.OptionsChanged += (_, _) => _store.SetLaunchOptions(session, controls.Options);
        return controls;
    }

    /// <summary>
    /// Message envoyé à une session : dans son terminal si elle tourne, sinon la session est lancée (reprise si elle a
    /// un historique) et le message lui est envoyé dès qu'elle accepte la saisie ; message vide (bouton Reprendre sans
    /// message de reprise) : lancée seule. Faux si elle n'a pas pu démarrer. <paramref name="fromInput"/> : message venu
    /// de la saisie, remis dans la saisie affichée après un échec ; faux pour une demande d'un autre logiciel, qui ne
    /// touche pas à la saisie.
    /// </summary>
    internal bool Relaunch(Session session, string text, bool fromInput = true)
    {
        if (FindRunning(session) is ISessionConsole running)
        {
            if (text.Length > 0)
                running.SendTextAsync(text, submit: true).Forget();
            return true;
        }
        Start(session, text.Length > 0 ? text : null);
        if (FindRunning(session) is not null)
            return true;
        // Démarrage en échec : il réaffiche la session dans une nouvelle vue, dont la saisie reçoit le message. Si la
        // saisie d'origine est encore affichée, elle y remet ensuite la commande tapée (ChatViewModel.SendAsync).
        if (fromInput && text.Length > 0 && _shown == session && _host.Content is SessionView view)
            view.Chat.RestoreDraft(text);
        return false;
    }

    private string ProjectsRootOf(SessionLaunchInfo info) => ProjectsRootOf(info.EnvironmentVariables);

    internal string ProjectsRootOf(IReadOnlyDictionary<string, string> variables) => _projectsRoot ?? TranscriptLocator.ProjectsRoot(variables);

    /// <summary>Connexion de Claude Code demandée par le bandeau de la session ; vrai une fois connecté.</summary>
    internal Func<IReadOnlyDictionary<string, string>, bool> ShowLogin { get; init; } = AccountsDialog.ConnectClaude;

    /// <summary>Réglage du compactage automatique, relu à chaque changement du contexte ; désactivé par défaut.</summary>
    internal Func<AutoCompactSettings> AutoCompact { get; init; } = () => AutoCompactSettings.Disabled;

    /// <summary>Modèle du résumé de fin de tour, vide pour aucun résumé.</summary>
    internal Func<string> SummaryModel { get; init; } = () => "";

    private TurnSummarizer? _summarizer;

    /// <summary>Réglages "Niveau de risque des autorisations" et "Réponse suggérée" du résumé de fin de tour.</summary>
    internal Func<bool> SummaryRisk { get; init; } = () => false;

    internal Func<bool> SummarySuggestion { get; init; } = () => false;

    /// <summary>Réglage "Suggérer le prochain message des sessions Mistral" (un prompt de plus sur le forfait).</summary>
    internal Func<bool> MistralSuggestion { get; init; } = () => false;

    private TurnSummarizer Summarizer => _summarizer ??= new TurnSummarizer(BackgroundClaude, SummaryModel, SummaryRisk, SummarySuggestion);

    /// <summary>Résumé de fin de tour arrivé pour une session, avec la phrase de l'annonce vocale.</summary>
    public event EventHandler<Session>? SummaryArrived;

    /// <summary>Début d'écoute, fin d'écoute ou échec d'une dictée, dans n'importe quelle session.</summary>
    public event EventHandler<DictationCue>? DictationCue;

    /// <summary>
    /// Fin d'un tour (réponse finie, question ou autorisation) : résumé "Fait / Reste" pour le tableau de bord, phrase de
    /// l'annonce vocale, risque ou suggestion. Ceux du tour précédent ne valent plus pour cette attente.
    /// </summary>
    private void Summarize(ActiveSession active)
    {
        if (active.Source() is { } source)
            SummarizeAsync(active, (summarizer, done) => summarizer.SummarizeAsync(active.Session.Id, source, active.Activity.WaitReason, done)).Forget();
    }

    /// <param name="summarize">Calcul du résumé, qui le rend par l'action donnée.</param>
    private async Task SummarizeAsync(IRunningSession running, Func<TurnSummarizer, Action<TurnSummary>, Task> summarize)
    {
        var session = running.Session;
        if (session.Summary is { } previous && previous != previous.WithoutWaitDetails())
        {
            _store.SetSummary(session, previous.WithoutWaitDetails());
            _sidebar.RefreshDashboard();
        }
        try
        {
            await summarize(Summarizer, summary =>
            {
                if (FindRunning(session) != running)
                    return;
                _store.SetSummary(session, summary);
                if (summary.Suggestion is { } suggestion)
                    running.Chat.PendingQuestion?.Suggest(suggestion);
                _sidebar.RefreshDashboard();
                SummaryArrived?.Invoke(this, session);
            });
        }
        catch (Exception exception)
        {
            // Résumé manqué : le tableau de bord garde le précédent.
            Log.Error("Résumé de fin de tour en échec", exception);
        }
    }

    /// <summary>
    /// Point de situation du tableau de bord : question au modèle donné, sans session ni outils, avec les variables
    /// (compte) de la première session lancée ; réponse brute, null sur un échec ou un délai dépassé.
    /// </summary>
    internal async Task<string?> AskAsync(string model, string prompt)
    {
        var environment = _active.Values.Select(active => active.Source()).OfType<CompactionSource>().FirstOrDefault()?.Environment
            ?? new Dictionary<string, string>();
        var result = await BackgroundClaude.RunAsync(BackgroundClaudeRequest.Ask(model, prompt, Path.GetTempPath(), environment,
            DashboardBriefing.RunTimeout), CancellationToken.None);
        return result.ExitCode == 0 ? result.Output : null;
    }

    /// <summary>Claude Code invisible qui résume les sessions ; remplacé par un faux dans les tests.</summary>
    internal IBackgroundClaude BackgroundClaude { get; init; } = new BackgroundClaudeRunner();

    /// <summary>Détection d'une session déjà ouverte dans l'application Claude ou un autre terminal ; remplaçable pour les tests.</summary>
    internal ExternalSessionDetector ExternalSessions { get; init; } = new();

    /// <summary>Compactage en arrière-plan de la session : copie de son historique résumée sans l'interrompre.</summary>
    private BackgroundCompaction CreateCompaction(ActiveSession active, SessionLaunchInfo info)
    {
        var compaction = new BackgroundCompaction(BackgroundClaude, () => SourceOf(active, info), AutoCompact,
            () => active.Activity.State is SessionState.Idle or SessionState.Finished);
        compaction.SwitchRequested += (_, compacted) => SwitchToCompacted(active, compacted);
        active.Chat.Switch = compaction.TrySwitch;
        return compaction;
    }

    /// <summary>Historique de la session lancée, repris par les Claude Code invisibles (compactage, question rapide) ; null tant qu'il n'existe pas.</summary>
    private CompactionSource? SourceOf(ActiveSession active, SessionLaunchInfo info)
    {
        // Identifiant relu à chaque appel : un /clear le change (FollowClear).
        var current = info with { ClaudeSessionId = active.Session.ClaudeSessionId };
        var path = TranscriptPath(current);
        return File.Exists(path)
            ? new CompactionSource(path, current.ClaudeSessionId, current.WorkingDirectory, current.EnvironmentVariables, active.Controls.Model)
            : null;
    }

    /// <summary>
    /// Bascule après un compactage : Claude Code est arrêté, le résumé est écrit dans le fichier .jsonl de la session
    /// comme un /compact (<see cref="CompactionLines"/>), puis la session est reprise sous le même identifiant et le
    /// message de l'utilisateur part ensuite. Ce qui est lié à l'identifiant (groupe d'onglets Claude in Chrome) est
    /// gardé. La saisie en cours et la position de lecture sont gardées ; la session regardée reste affichée.
    /// </summary>
    private void SwitchToCompacted(ActiveSession active, CompactionSwitch compacted)
    {
        var session = active.Session;
        if (Find(session) != active)
            return;
        var shown = _shown;
        var draft = active.Chat.DraftMessage;
        var distance = shown?.Id == session.Id ? active.View.DistanceFromBottom : 0;
        End(active);
        try
        {
            CompactionLines.Append(TranscriptPath(_store.GetLaunchInfo(session)), compacted.Summary);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Session reprise sans compactage : le message de l'utilisateur part quand même.
            Log.Error("Écriture du compactage dans la session en échec", exception);
            _dialogs.ShowError(Localizer.Instance["Compact"],
                Localizer.Instance.Format("The summary could not be written to the session: {0}", exception.Message));
        }
        Start(session, compacted.Message, justStopped: true);
        if (distance > 0)
            Find(session)?.View.KeepDistanceFromBottom(distance);
        if (draft is not null)
            Find(session)?.Chat.SetDraft(draft);
        // Start affiche la session lancée (taille de la pseudo-console) : la session regardée revient.
        if (shown is not null && shown.Id != session.Id)
        {
            if (Find(shown) is { } running)
                Show(shown, running.View);
            else
                ShowHistory(shown);
        }
        _sidebar.Rebuild();
    }

    /// <summary>Shell du terminal de commandes d'une session : PowerShell dans son dossier, avec ses variables d'environnement.</summary>
    internal Func<SessionLaunchInfo, TerminalLaunchSpec> CreateShellSpec { get; init; } =
        info => CommandShell.DefaultSpec(info.WorkingDirectory, info.EnvironmentVariables);

    /// <summary>Une commande part vers le terminal de commandes d'une session : l'onglet "Terminal" doit s'afficher.</summary>
    public event EventHandler<ActiveSession?>? ShellRequested;

    /// <summary>Déplacement des fichiers .jsonl ; réglable par les tests (délais d'attente).</summary>
    internal TranscriptMover Mover { get; init; } = new();

    /// <summary>Travail sur les fichiers avec sa fenêtre d'attente (<see cref="ProgressDialog"/>) ; remplacé dans les tests.</summary>
    internal Func<string, string, Func<Task>, Task> RunWithProgress { get; init; } = ProgressDialog.RunAsync;

    /// <summary>Déplacements de sessions vers un autre projet, un autre dossier ou un autre environnement.</summary>
    internal SessionMoves Moves { get; }

    /// <summary>Rechargement des plugins dans les sessions en cours.</summary>
    internal SessionPluginReloads Plugins { get; }

    internal Dispatcher Dispatcher => _host.Dispatcher;

    private async void OnMoveRequested(object? sender, SessionMove move) => await Moves.MoveAsync(move.Session, move.Project, move.Environment);

    private async void OnFolderChangeRequested(object? sender, FolderChange change) => await Moves.ChangeFolderAsync(change.Project, change.Folder);

    private async void OnEnvironmentMoveRequested(object? sender, EnvironmentMove move) => await Moves.MoveEnvironmentAsync(move.Environment, move.Target);

    /// <summary>Historique de la session relu s'il est affiché (son fichier .jsonl a pu changer de place).</summary>
    internal void RefreshHistory(Session session)
    {
        if (_shown == session && _history?.Session == session)
            ShowHistory(session);
    }

    private void ApplyTranscript(ActiveSession active, TranscriptSnapshot snapshot)
    {
        // Session arrêtée ou relancée depuis la lecture : l'état lu ne la concerne plus.
        if (Find(active.Session) != active)
            return;
        active.LastTranscript = snapshot;
        if (_shown == active.Session)
            ShownTranscriptChanged?.Invoke(this, ShownTranscript.Of(active));
        active.Controls.SyncPermissionMode(snapshot.PermissionMode, snapshot.PermissionModeAt);
        active.Controls.SyncLogin(snapshot.LoginRequired, snapshot.StateAt);
        if (snapshot.StateAt is not null)
            active.LoginPrompt.Stop();
        ApplyActivity(active, active.Activity with { Transcript = snapshot });
    }

    private void ApplyRelay(ActiveSession active, RelaySnapshot snapshot)
    {
        if (Find(active.Session) != active)
            return;
        if (snapshot.Status is { } status)
            Usage.Update(status);
        if (snapshot.Hooks.ClearedTo is { } cleared && cleared != active.Session.ClaudeSessionId)
            FollowClear(active, cleared);
        var finished = active.Activity.Hooks?.State == SessionState.Running && snapshot.Hooks.State == SessionState.Finished;
        if (finished)
            active.PluginReload.OnResponseFinished();
        active.Chat.ApplyRelay(snapshot.Hooks, snapshot.Permissions);
        ApplyActivity(active, active.Activity with { Hooks = snapshot.Hooks, Status = snapshot.Status?.Data });
        if (finished)
            ResponseFinished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// État retenu (hooks, barre d'état, .jsonl et écran du terminal fusionnés) vers le chat, la barre latérale et la
    /// barre de session. Le compactage automatique ne suit que le contexte mesuré par la barre d'état : l'estimation
    /// tirée du .jsonl peut compter une fenêtre de 200 000 jetons pour une session à 1 million.
    /// </summary>
    private void ApplyActivity(ActiveSession active, SessionActivity activity)
    {
        active.Activity = activity;
        active.Chat.ApplyActivity(activity);
        _sidebar.UpdateSessionContext(active.Session, activity.ContextPercent);
        active.Controls.ContextPercent = activity.ContextPercent;
        active.Controls.Compaction?.OnContextPercent(activity.StatusContextPercent);
        SendWhenReady(active);
        Plugins.Send(active);
        RefreshState(active);
    }

    /// <summary>
    /// État de la session vers la barre latérale et les notifications, avec ce que seul HAICtor sait : démarrage avec
    /// un message à envoyer (<see cref="ChatViewModel.IsStarting"/>), session sous les yeux de l'utilisateur.
    /// </summary>
    private void RefreshState(ActiveSession active)
    {
        var now = DateTimeOffset.Now;
        active.Activity = active.Activity with
        {
            Starting = active.Chat.IsStarting,
            SeenAt = DisplayedSession == active && IsWindowActive() ? now : active.Activity.SeenAt,
            Unread = active.Session.Unread,
        };
        var previous = active.Session.State;
        var state = active.Activity.StateAt(now);
        active.Session.NoteExchange(active.Activity.LastExchangeAt);
        active.Controls.LastExchangeAt = active.Session.LastExchangeAt;
        active.Controls.IsWorking = state == SessionState.Running;
        active.IdleSince = state is SessionState.Idle or SessionState.Finished ? active.IdleSince ?? now : null;
        _sidebar.UpdateSessionState(active.Session, state);
        if (previous == SessionState.Running && state is SessionState.WaitingForInput or SessionState.Finished or SessionState.Idle)
            Summarize(active);
        ActivityChanged?.Invoke(this, active);
        Moves.OnStateRefreshed(active);
        // Bascule demandée par le bouton Compacter pendant un tour : faite au retour au repos, hors de ce rafraîchissement.
        if (state is SessionState.Idle or SessionState.Finished && active.Controls.Compaction is { IsSwitchRequested: true } compaction)
            Dispatcher.BeginInvoke(() =>
            {
                if (Find(active.Session) == active)
                    compaction.SwitchIfRequested();
            });
    }

    /// <summary>La fenêtre de HAICtor est active et non réduite ; remplaçable pour les tests.</summary>
    internal Func<bool> IsWindowActive { get; init; }

    /// <summary>La fenêtre est redevenue active : la réponse finie de la session affichée est vue.</summary>
    public void OnWindowActivated()
    {
        MarkSeen(_shown);
        RefreshDisplayed();
    }

    /// <summary>Session affichée : sa réponse finie est vue.</summary>
    private void RefreshDisplayed()
    {
        if (DisplayedSession is { } active)
            RefreshState(active);
        else if (DisplayedAgent is { } agent)
            RefreshAgentState(agent);
    }

    /// <summary>
    /// Claude Code prêt, hook SessionStart reçu et invite qui lit le clavier : le chat lui envoie le message en
    /// attente (saisi pendant le démarrage, de relance depuis l'historique, résumé d'un compactage). Le hook seul
    /// ne suffit pas, il précède l'invite ; l'invite seule non plus, elle peut servir à une question posée avant le
    /// hook (confiance du dossier).
    /// </summary>
    private static void SendWhenReady(ActiveSession active)
    {
        if (active.Activity.Hooks?.State is SessionState.Idle or SessionState.Finished or SessionState.WaitingForInput
            && active.IsInputReady)
            active.Chat.Ready();
    }

    /// <summary>L'état d'une session qui tourne a été relu, quel que soit son agent.</summary>
    public event EventHandler<IRunningSession>? ActivityChanged;

    /// <summary>
    /// Sessions qui travaillent (réponse en cours, sous-agent, travail de fond), coupées net par une fermeture de
    /// HAICtor. Une question ou une autorisation en attente n'en fait pas partie.
    /// </summary>
    public IReadOnlyList<Session> WorkingSessions()
    {
        var now = DateTimeOffset.Now;
        return _active.Values.Where(a => a.Activity.IsWorkingAt(now) || a.Activity.RunningSubagents > 0)
            .Select(a => a.Session)
            .Concat(_agents.Values.Where(v => v.Agent.IsRunning).Select(v => v.Session)).ToList();
    }

    /// <summary>
    /// Saisie en cours dans un chat (session lancée ou historique affiché) : dictée, ou texte non envoyé modifié depuis
    /// moins de <see cref="ChatViewModel.TypingIdleDelay"/>. Retient une mise à jour en attente.
    /// </summary>
    public bool IsTyping() =>
        _active.Values.Any(active => active.Chat.IsTyping) || _agents.Values.Any(agent => agent.Chat.IsTyping)
        || _history?.Chat.IsTyping == true;

    /// <summary>
    /// Redémarrage pour une mise à jour : les sessions qui attendent une réponse (question, autorisation) sont notées
    /// pour être relancées au démarrage suivant, et le texte non envoyé de chaque session (saisie, réponse libre d'une
    /// question) est gardé pour y être remis (<see cref="AskAgainAfterUpdate"/>).
    /// </summary>
    public void KeepForRestart()
    {
        var now = DateTimeOffset.Now;
        var waiting = _active.Values
            .Where(a => a.Activity.StateAt(now) == SessionState.WaitingForInput || a.Activity.AsksInTerminal)
            .Select(a => a.Session)
            .Concat(_agents.Values.Where(v => v.State == SessionState.WaitingForInput).Select(v => v.Session)).ToList();
        foreach (var session in waiting)
            session.AskAgainAtStartup = true;

        var unsent = _drafts.ToDictionary(pair => pair.Key, pair => (Draft: (string?)pair.Value, Answer: (string?)null));
        if (_history is { } history && history.Chat.DraftMessage is { } shownDraft)
            unsent[history.Session.Id] = (shownDraft, null);
        foreach (var running in Running)
        {
            if (running.Chat.DraftMessage is not null || running.Chat.UnsentAnswer is not null)
                unsent[running.Session.Id] = (running.Chat.DraftMessage, running.Chat.UnsentAnswer);
        }
        foreach (var session in _store.Sessions)
        {
            var (draft, answer) = unsent.GetValueOrDefault(session.Id);
            session.UnsentDraft = draft;
            session.UnsentAnswer = answer;
        }
        if (waiting.Count > 0 || unsent.Count > 0)
            _store.SaveSessions();
    }

    /// <summary>Message envoyé à la reprise d'une session arrêtée sur une question par le redémarrage d'une mise à jour.</summary>
    internal const string UpdatedQuestionPrompt =
        "HAICtor has just restarted for an update. Please ask your last question again, or restart the interrupted action.";

    /// <summary>
    /// Démarrage de HAICtor : les sessions arrêtées sur une question par une mise à jour sont relancées, l'agent y
    /// repose sa question, et le texte non envoyé avant la fermeture revient dans sa session, sans être envoyé. À appeler
    /// avant tout affichage de session : la zone centrale revient ensuite au texte d'attente.
    /// </summary>
    public void AskAgainAfterUpdate()
    {
        var sessions = _store.Sessions.Where(s => s.AskAgainAtStartup).ToList();
        var unsent = _store.Sessions.Where(s => s.UnsentDraft is not null || s.UnsentAnswer is not null).ToList();
        if (sessions.Count == 0 && unsent.Count == 0)
            return;
        foreach (var session in sessions)
            session.AskAgainAtStartup = false;
        foreach (var session in sessions)
        {
            Log.Info($"Session \"{session.Name}\" relancée après la mise à jour : question à reposer");
            Start(session, Localizer.Instance[UpdatedQuestionPrompt]);
        }
        foreach (var session in unsent)
        {
            if (FindRunning(session) is { } running)
                running.Chat.RestoreUnsent(session.UnsentDraft, session.UnsentAnswer);
            else
                _drafts[session.Id] = WithAnswer(session.UnsentDraft, session.UnsentAnswer);
            session.UnsentDraft = null;
            session.UnsentAnswer = null;
        }
        _store.SaveSessions();
        if (sessions.Count > 0 && _sidebar.SelectedNode is null)
            Show(null, _placeholder);
    }

    /// <summary>Saisie complétée par une réponse libre, à la ligne, avant ses pièces jointes.</summary>
    private static string WithAnswer(string? draft, string? answer)
    {
        if (answer is null)
            return draft ?? "";
        var (text, paths) = ChatMessage.Parse(draft ?? "");
        return ChatMessage.Compose(text.Trim().Length == 0 ? answer : text.TrimEnd() + Environment.NewLine + answer, paths);
    }

    /// <summary>Arrête la session : tous ses processus sont tués, son chat reste affiché et la saisie la relance.</summary>
    public void Stop(Session session)
    {
        if (Find(session) is { } active)
            End(active);
        else if (FindAgent(session) is { } agent)
            EndAgent(agent);
    }

    /// <summary>Fermeture de l'application : toutes les sessions sont arrêtées, aucun processus ne reste.</summary>
    public void Dispose()
    {
        _sidebar.SessionSelected -= OnSessionSelected;
        _sidebar.PropertyChanged -= OnSidebarChanged;
        _sidebar.SessionStartRequested -= OnStartRequested;
        _sidebar.SessionStartWithPromptRequested -= OnStartWithPromptRequested;
        _sidebar.SessionStopRequested -= OnStopRequested;
        _sidebar.SessionUnreadChanged -= OnUnreadChanged;
        _sidebar.SessionMoveRequested -= OnMoveRequested;
        _sidebar.ProjectFolderChangeRequested -= OnFolderChangeRequested;
        _sidebar.EnvironmentMoveRequested -= OnEnvironmentMoveRequested;
        _theme.Changed -= OnThemeChanged;
        _store.SessionRenamed -= OnSessionRenamed;
        _store.SessionArchivedChanged -= OnCodexArchivedChanged;
        _store.SessionsDeleted -= OnSessionsDeleted;
        _memoryTimer.Stop();
        _sleepTimer.Stop();
        _mistralReading?.Stop();
        _codexReading?.Stop();
        Plugins.Dispose();
        _history?.Dispose();
        _history = null;
        foreach (var active in _active.Values)
        {
            active.Exited -= OnExited;
            active.Dispose();
            // Dernière activité enregistrée : sans elle, la fin du tour coupé passerait pour une session ouverte ailleurs.
            _store.SetState(active.Session, SessionState.Ended);
        }
        _active.Clear();
        foreach (var agent in _agents.Values)
        {
            agent.Dispose();
            _store.SetState(agent.Session, SessionState.Ended);
        }
        _agents.Clear();
        Bar.Dispose();
    }

    private TerminalPalette Palette => _theme.IsDark ? TerminalPalette.Dark : TerminalPalette.Light;

    private void OnSessionSelected(object? sender, Session session)
    {
        // Le chat (et le terminal) d'une session qui vient de s'arrêter reste affiché tant qu'elle est sélectionnée.
        if (FindRunning(session) is { } running)
            Show(session, running.View);
        // Session d'un autre agent sans copie de son fil (créée hors de HAICtor) : seul cet agent peut le redonner.
        else if (_shown != session && session.Provider != SessionProvider.Claude
                 && !KindOf(session.Provider).Threads.Exists(session.AgentSessionId))
            Start(session);
        else if (_shown != session)
            ShowHistory(session);
    }

    /// <summary>Plus rien n'est sélectionné (session supprimée, sélection retirée) : texte d'attente.</summary>
    private void OnSidebarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SidebarViewModel.SelectedNode) && _sidebar.SelectedNode is null && _shown is not null)
            Show(null, _placeholder);
    }

    private void OnStartRequested(object? sender, Session session) => Start(session);

    private void OnStartWithPromptRequested(object? sender, (Session Session, string Prompt) start) => Start(start.Session, start.Prompt);

    private void OnStopRequested(object? sender, Session session) => Stop(session);

    /// <summary>Session marquée vue ou non vue : une session active est réévaluée.</summary>
    private void OnUnreadChanged(object? sender, Session session)
    {
        if (Find(session) is { } active)
            RefreshState(active);
        else if (FindAgent(session) is { } agent)
            RefreshAgentState(agent);
    }

    /// <summary>Session sous les yeux de l'utilisateur (affichée, fenêtre active) ou qui reçoit un message : elle est vue.</summary>
    private void MarkSeen(Session? session)
    {
        if (session is not null && IsWindowActive())
            _sidebar.SetUnread(session, false);
    }

    /// <summary>Claude Code s'est arrêté de lui-même : la session est terminée, son écran reste lisible.</summary>
    private void OnExited(object? sender, EventArgs e)
    {
        if (sender is ActiveSession active && Find(active.Session) == active)
            End(active);
    }

    internal void End(ActiveSession active)
    {
        active.Exited -= OnExited;
        _active.Remove(active.Session.Id);
        _summarizer?.Cancel(active.Session.Id);
        active.Chat.End(text => Relaunch(active.Session, text));
        active.Dispose();
        MarkEnded(active.Session);
        // Le chat de la session arrêtée reste affiché : ses sous-agents aussi, arrêtés avec elle.
        if (_shown == active.Session)
            ShownTranscriptChanged?.Invoke(this, ShownTranscript.Of(active) is { } shown ? shown with { Snapshot = shown.Snapshot?.Ended() } : null);
        UpdateBar();
        // Barre gardée à l'arrêt : même contexte qu'avant l'arrêt.
        if (_stopped is { } stopped && _shown == active.Session)
            stopped.ContextPercent = active.Controls.ContextPercent;
        ShownSessionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Session Claude ou Mistral arrêtée : minuteries arrêtées s'il n'en reste aucune, état Arrêtée dans la barre latérale.</summary>
    private void MarkEnded(Session session)
    {
        if (_active.Count == 0 && _agents.Count == 0)
        {
            _memoryTimer.Stop();
            _sleepTimer.Stop();
        }
        // Réponse pas encore vue (mise en veille, arrêt) : elle reste à lire une fois l'agent arrêté.
        if (session.State == SessionState.Finished)
            _sidebar.SetUnread(session, true);
        _sidebar.UpdateSessionState(session, SessionState.Ended);
    }

    /// <summary>
    /// Texte tapé dans l'arborescence : il part dans la saisie (ou le terminal) de la session affichée, qui prend le
    /// clavier. Faux sans session affichée.
    /// </summary>
    public bool TypeIntoShown(TextCompositionEventArgs e)
    {
        if (_host.Content is not SessionView view)
            return false;
        view.FocusContentNow();
        if (Keyboard.FocusedElement is not System.Windows.UIElement target)
            return false;
        target.RaiseEvent(new TextCompositionEventArgs(e.Device, e.TextComposition) { RoutedEvent = TextCompositionManager.TextInputEvent });
        return true;
    }

    /// <param name="session">Session affichée, null pour le texte d'attente.</param>
    private void Show(Session? session, object content)
    {
        // Saisie d'une session qui ne tourne pas : son chat va être recréé, elle est gardée pour son retour.
        if (_shown is { } previous && _host.Content is SessionView { Chat: { IsEnded: true } chat } && chat.DraftMessage is { } draft)
            _drafts[previous.Id] = draft;
        // L'historique remplacé cesse de suivre son fichier .jsonl.
        if (_history is { } history && history.View != content)
        {
            history.Dispose();
            _history = null;
        }
        _shown = session;
        _host.Content = content;
        _stopped = null;
        ShownTranscriptChanged?.Invoke(this, session is null ? null : ShownTranscript.Of(Find(session)));
        UpdateBar();
        ShownSessionChanged?.Invoke(this, EventArgs.Empty);
        // Session ouverte depuis l'arborescence (clic, flèches) : le clavier y reste pour passer à la suivante.
        if (content is SessionView view && Keyboard.FocusedElement is not TreeViewItem)
            view.FocusContent();
        MarkSeen(session);
        // Session active affichée : sa réponse finie est vue. Avant son ajout aux sessions actives (lancement),
        // Start s'en charge.
        RefreshDisplayed();
    }

    /// <summary>Session affichée dont le terminal tourne et dont la vue est à l'écran.</summary>
    private ActiveSession? DisplayedSession =>
        _shown is { } session && Find(session) is { } found && _host.Content == found.View ? found : null;

    /// <summary>
    /// La barre de session suit la session affichée : ses choix en cours si elle tourne, ceux de son prochain
    /// lancement si elle est arrêtée (<see cref="_stopped"/>, gardés tant qu'elle reste affichée).
    /// </summary>
    private void UpdateBar()
    {
        var active = DisplayedSession;
        var agent = DisplayedAgent;
        if (active is not null || agent is not null || _host.Content is not SessionView view)
            _stopped = null;
        else
        {
            _stopped ??= StoppedControls(_shown!);
            // Le chat d'une session arrêtée connaît son fournisseur par ces contrôles (commandes "/" d'un autre agent que Claude Code).
            if (view.Chat.Input.Controls is null)
                view.Chat.Input.Controls = _stopped;
        }
        Bar.Current = active?.Controls ?? agent?.Controls ?? _stopped;
        Bar.Chat = active?.Chat ?? agent?.Chat;
    }

    /// <summary>Barre de la session arrêtée affichée, null si la session affichée tourne ou s'il n'y en a pas.</summary>
    private SessionControls? _stopped;

    /// <summary>
    /// Mémoire de chaque session active vers la barre latérale (minuterie, toutes les 3 s), état réévalué s'il
    /// a changé avec le temps (message envoyé resté sans suite).
    /// </summary>
    internal void RefreshMemory()
    {
        foreach (var active in _active.Values.ToList())
        {
            _sidebar.UpdateSessionMemory(active.Session, active.MemoryBytes);
            if (active.Activity.State != active.Session.State)
                RefreshState(active);
        }
        foreach (var agent in _agents.Values)
            _sidebar.UpdateSessionMemory(agent.Session, agent.MemoryBytes);
    }

    /// <summary>Inactivité après laquelle une session non affichée est mise en veille, null pour jamais.</summary>
    internal Func<TimeSpan?> SleepAfter { get; init; } = () => null;

    /// <summary>Mémoire (octets) au-dessus de laquelle la mise en veille agit, null pour toujours.</summary>
    internal Func<long?> SleepAboveMemory { get; init; } = () => null;

    /// <summary>Mémoire (octets) utilisée par HAICtor et ses sessions, comparée à <see cref="SleepAboveMemory"/>.</summary>
    internal Func<long> UsedMemory { get; init; } = () => 0;

    /// <summary>Sessions en Remote Control jamais mises en veille : elles restent joignables à distance.</summary>
    internal Func<bool> SleepSkipsRemoteControl { get; init; } = () => false;

    /// <summary>Compte de chaque session lu pour la dictée (bouton grisé pour un compte sans dictée) ; null : non lu.</summary>
    internal Core.Accounts.DictationAccounts? DictationAccounts { get; init; }

    private async Task CheckDictationAccountAsync(ActiveSession active, IReadOnlyDictionary<string, string> variables)
    {
        if (DictationAccounts is { } accounts)
            active.Chat.Dictation.AccountAllows = await accounts.AllowsDictationAsync(variables);
    }

    /// <summary>Langue de la dictée passée à Claude Code (réglage language) au lancement d'une session, vide pour l'anglais.</summary>
    internal Func<string> DictationLanguage { get; init; } = () => "";

    /// <summary>
    /// Mise en veille (minuterie, toutes les minutes) : l'agent est arrêté dans les sessions inactives depuis
    /// <see cref="SleepAfter"/> pour rendre leur mémoire. Avec un seuil (<see cref="SleepAboveMemory"/>), seulement
    /// tant que HAICtor et ses sessions le dépassent, les plus anciennement inactives d'abord. Leur historique reste
    /// lisible et le premier message les reprend.
    /// </summary>
    internal void SleepIdleSessions()
    {
        if (SleepAfter() is not { } delay)
            return;
        var limit = SleepAboveMemory();
        var used = limit is null ? 0 : UsedMemory();
        if (used <= limit)
            return;
        var now = DateTimeOffset.Now;
        foreach (var running in Running.Where(running => CanSleep(running, now, delay)).OrderBy(running => running.IdleSince).ToList())
        {
            if (used <= limit)
                break;
            used -= running.MemoryBytes;
            Log.Info($"Session \"{running.Session.Name}\" mise en veille après {delay.TotalMinutes:0} min d'inactivité");
            StopKeepingDraft(running);
        }
    }

    /// <summary>Session non affichée arrêtée : sa saisie non envoyée revient dans le chat de l'historique, puis de la reprise.</summary>
    private void StopKeepingDraft(IRunningSession running)
    {
        var draft = running.Chat.DraftMessage;
        Stop(running.Session);
        if (draft is not null)
            _drafts[running.Session.Id] = draft;
    }

    /// <summary>
    /// Session inactive (réponse finie, vue ou non, rien en cours ni en attente, aucun sous-agent ni travail de fond)
    /// depuis au moins <paramref name="delay"/>, non affichée, sans commande dans son terminal, compactage,
    /// changement d'agent ni déplacement, et hors Remote Control (Claude) si le réglage l'exclut. Une réponse non vue
    /// reste à lire (<see cref="MarkEnded"/>).
    /// </summary>
    private bool CanSleep(IRunningSession running, DateTimeOffset now, TimeSpan delay) =>
        running.IdleSince is { } since && now - since >= delay
        && running.Session.State is SessionState.Idle or SessionState.Finished
        && _shown != running.Session
        && CanStop(running)
        && !(running is ActiveSession && running.Session.RemoteControl && SleepSkipsRemoteControl());

    /// <summary>
    /// Rien ne serait perdu à l'arrêt de l'agent : aucun travail en cours ni en attente, aucune commande dans le
    /// terminal, ni compactage, changement d'agent ou déplacement.
    /// </summary>
    private bool CanStop(IRunningSession running) =>
        !running.Shell.IsRunning
        && running.Controls.SwitchDot is null
        && running.Session.PendingMoveFrom is null
        && !Moves.IsMoving(running.Session)
        && running switch
        {
            ActiveSession active => active.Activity.RunningSubagents == 0
                && active.Controls.Compaction?.State != CompactionState.Running,
            AgentSession agent => agent.IsAtRest,
            _ => false,
        };

    /// <summary>Inactivité après laquelle la mémoire physique d'une session non affichée est vidée.</summary>
    internal static readonly TimeSpan TrimAfter = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Vidage mémoire (minuterie, toutes les minutes) : les processus des sessions inactives depuis
    /// <see cref="TrimAfter"/>, non affichées, rendent leur mémoire physique (pages dans le fichier d'échange, reprises
    /// à la demande). Une fois par période d'inactivité, avant la mise en veille ou sans elle.
    /// </summary>
    internal void TrimIdleSessions()
    {
        var now = DateTimeOffset.Now;
        foreach (var active in _active.Values)
        {
            if (active.IdleSince is not { } since || now - since < TrimAfter || active.TrimmedForIdleSince == since
                || active.Session.State is not (SessionState.Idle or SessionState.Finished)
                || active.Activity.RunningSubagents > 0
                || _shown == active.Session
                || active.Shell.IsRunning)
                continue;
            active.TrimmedForIdleSince = since;
            var before = active.MemoryBytes;
            active.TrimMemory();
            Log.Info($"Session \"{active.Session.Name}\" : mémoire physique vidée ({before / 1048576} Mo -> {active.MemoryBytes / 1048576} Mo)");
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        var palette = Palette;
        foreach (var active in _active.Values)
        {
            active.Terminal.Palette = palette;
            active.Shell.Palette = palette;
        }
        foreach (var agent in _agents.Values)
        {
            agent.Shell.Palette = palette;
            agent.Console.Palette = palette;
        }
        if (_host.Content is SessionView { Terminal: { } shown })
            shown.Palette = palette;
    }
}
