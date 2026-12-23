using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HAICtor.Accounts;
using HAICtor.Audio;
using HAICtor.Core.Chat;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Reminders;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;
using HAICtor.Core.Stats;
using HAICtor.Core.Storage;
using HAICtor.Core.Sync;
using HAICtor.Core.Transcripts;
using HAICtor.Core.Usage;
using HAICtor.Core.ViewModels;
using System.Net.Http;
using System.Windows.Threading;
using HAICtor.Dialogs;
using HAICtor.Notifications;
using HAICtor.Prerequisites;
using HAICtor.Reminders;
using HAICtor.Sessions;
using HAICtor.Statistics;
using HAICtor.Settings;
using HAICtor.Sync;
using HAICtor.Theming;
using HAICtor.Updates;

namespace HAICtor;

public partial class MainWindow : Window
{
    private readonly AppPaths _paths;
    private readonly AppSettings _settings;
    private readonly ThemeManager _themeManager;
    private readonly WpfDialogs _dialogs = new();

    /// <summary>Horloge des heures de dernière activité (barre de session, bulles du chat), avancée toutes les 10 s.</summary>
    private readonly DispatcherTimer _activityClock;

    public MainWindow(AppPaths paths, AppSettings settings, ThemeManager themeManager)
    {
        _paths = paths;
        _settings = settings;
        _themeManager = themeManager;
        _placement = new WindowPlacementKeeper(this, settings);
        ChatDisplay.Instance.ShowThinking = settings.ShowThinking;
        ChatDisplay.Instance.DictationGesture = settings.DictationGesture;
        ChatDisplay.Instance.DictationShortcut = settings.DictationShortcut;
        ChatDisplay.Instance.ResumeMessage = settings.GetResumeMessage();
        InitializeComponent();
        var store = new WorkspaceStore(paths) { DefaultLaunchOptions = () => settings.NewSessionOptions };
        _store = store;
        Core.Sessions.ModelCatalog.SetDefault(settings.NewSessionOptions.Model);
        if (store.RemoveSessionsWithoutTranscript(TranscriptLocator.ProjectsRoot) is > 0 and var lost)
            Log.Info($"{lost} session(s) retirée(s) : fichier .jsonl supprimé par Claude Code.");
        SidebarModel = new SidebarViewModel(store, settings, _dialogs, new WindowsRecycleBin());
        Sessions = new SessionManager(SessionHost, store, SidebarModel, themeManager, _dialogs)
        {
            AutoCompact = settings.GetAutoCompact,
            SummaryModel = () => settings.TurnSummaryModel,
            SummaryRisk = () => settings.SummaryRisk,
            SummarySuggestion = () => settings.SummarySuggestion,
            MistralSuggestion = () => settings.MistralSuggestion,
            SleepAfter = settings.GetSleepAfter,
            SleepSkipsRemoteControl = () => settings.SleepSkipsRemoteControl,
            SleepAboveMemory = settings.GetSleepAboveMemory,
            UsedMemory = () => _ram?.History.Latest?.HaictorGroupBytes ?? 0,
            DictationLanguage = () => settings.DictationLanguage,
            CreateVoicePeer = () => new WebRtcPeer(Path.Combine(paths.LocalDataDirectory, "WebView2Voice"), Dispatcher),
            DictationAccounts = new Core.Accounts.DictationAccounts(Accounts.AccountsDialog.CreateClaudeAuth),
        };
        Activated += (_, _) => Sessions.OnWindowActivated();
        _activityClock = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background,
            (_, _) => ActivityClock.Instance.Tick(), Dispatcher);
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, NativeMethods.TrimMemory);
            PauseAnimationsWhileMinimized();
        };
        SessionBar.DataContext = Sessions.Bar;
        Statistics = new StatisticsService(paths, Sessions.Usage, () => StatisticsOpener.ConfigDirectories(store), UsageHttp);
        _statistics = new StatisticsOpener(Statistics, store, OpenStatisticsSession, themeManager);
        _contentSearch = new SidebarContentSearch(SidebarModel.Filter, text => Statistics.Database.SearchTexts(text));
        Statistics.Updated += (_, _) => _contentSearch.Refresh();
        UsageModel = new UsageBarViewModel(Sessions.Usage, estimates: Statistics.Estimates);
        UsageBar.DataContext = UsageModel;
        Sessions.Bar.PropertyChanged += (_, _) =>
            UsageModel.ShownProvider = Sessions.Bar.Current?.Provider ?? Core.Model.SessionProvider.Claude;
        Sessions.MistralPlan.Changed += (_, _) => UsageModel.UpdateMistralPlan(Sessions.MistralPlan.Current);
        Sessions.CodexPlan.Changed += (_, _) => UsageModel.UpdateCodexPlan(Sessions.CodexPlan.Current);
        Sessions.CodexPlanRead += Statistics.Gauges.RecordCodex;
        UsageBar.StatisticsRequested += (_, _) => _statistics.Show();
        AddHandler(Chat.ImageViewer.RequestEvent, new RoutedEventHandler(OnImageViewRequest));
        AddHandler(Panels.FilesPanel.RequestEvent, new RoutedEventHandler(OnFilePreviewRequest));
        Panels.FilesPanel.BrowserDataFolder = Path.Combine(paths.LocalDataDirectory, "WebView2");
        ImageViewer.IsVisibleChanged += (_, _) => FilesView.BrowserSuspended = ImageViewer.IsOpen;
        _ram = new RamMonitor(Sessions, UsageModel, Dispatcher);
        UsageBar.MemoryRequested += (_, _) => ShowRamWindow();
        _usagePoller = new AccountUsagePoller(new AccountUsageClient(UsageHttp), Sessions.Usage,
            context: new DispatcherSynchronizationContext(Dispatcher));
        Sessions.ResponseFinished += (_, _) =>
        {
            _usagePoller.RequestRefresh();
            Statistics.RequestScan();
        };
        Sessions.ShownSessionChanged += (_, _) =>
        {
            RefreshChangesTab();
            MemoryView.Model = Sessions.ShownSession?.Memory;
            FilesView.Model = Sessions.ShownSession?.Files;
            ShellPanel.Shell = Sessions.ShownSession?.Shell;
            CommandsView.Chat = (SessionHost.Content as Chat.SessionView)?.Chat;
        };
        ClaudeApp = new ClaudeAppWatcher(store, settings, SidebarModel);
        SpeechFiles = new SpeechFiles(paths.SpeechDirectory);
        SpeechDownload = new SpeechDownload(SpeechFiles, SpeechHttp);
        Notifications = new WaitingNotifications(Sessions, SidebarModel, settings, this, new TrayNotificationDisplay(),
            new PiperSpeech(SpeechFiles, () => SpeechFiles.VoiceFor(settings.AnnounceVoice), () => settings.AnnounceVolume, Dispatcher));
        SessionRequests = new SessionRequestService(paths, settings, store, SidebarModel, Sessions, Dispatcher, AboutContent.Version,
            (id, message) => Notifications.ShowMessage("HAICtor", message, id), () => this.BringToFront(),
            () => _sync is { } sync && _commonPlugins is { } plugins ? ConfigSyncSetup.SyncOnceAsync(sync, plugins) : Task.FromResult((false, Localizer.Instance["Synchronization is not ready."])));
        Prerequisites = new PrerequisitesOpener(settings, paths, this, PrerequisiteUpdatesItem, Sessions.FreeAgentAsync,
            (title, message) => Notifications.ShowMessage(title, message));
        Reminders = new ReminderScheduler(new ReminderStore(paths.RemindersFile));
        ReminderBanner.Scheduler = Reminders;
        ClaudeCodeWatch = CreateClaudeCodeWatch();
        ClaudeCodeBanner.Watch = ClaudeCodeWatch;
        Updates.WorkingSessions = Sessions.WorkingSessions;
        Updates.IsTyping = Sessions.IsTyping;
        UpdateBanner.Updates = Updates;
        Reminders.Changed += (_, _) => RefreshRemindersItem();
        _ringer = new ReminderRinger(Reminders, this, alert => Notifications.ShowMessage(alert.Title, alert.Message), _bell);
        RefreshRemindersItem();
        _dictationSounds = new DictationSounds(() => settings.DictationSounds, () => settings.DictationSoundsVolume);
        Supervisor = CreateSupervisor();
        WakeWord = new WakeWordService(settings, SpeechFiles, this, Dispatcher);
        WakeWordItem.DataContext = WakeWord;
        // Modèle Vosk arrivé par un téléchargement : l'écoute du mot clé démarre sans attendre le prochain démarrage.
        SpeechDownload.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SpeechDownload.IsRunning) && !SpeechDownload.IsRunning && !WakeWord.IsListening)
                WakeWord.Restart();
        };
        Sessions.DictationCue += (_, cue) => _dictationSounds.Play(cue);
        Sessions.ShellRequested += (_, _) =>
        {
            FoldRightPanel(false);
            RightPanel.SelectedItem = TerminalTab;
        };
        // Place du chevron de repli au bout de la rangée d'onglets, qui passe à la ligne au lieu d'aller dessous.
        RightPanel.ApplyTemplate();
        if (RightPanel.Template.FindName("HeaderPanel", RightPanel) is FrameworkElement header)
            header.Margin = new Thickness(header.Margin.Left, header.Margin.Top, FoldButton.Width + 4, header.Margin.Bottom);
        RightPanel.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == RightPanel)
                ShellPanel.IsShown = RightPanel.SelectedItem == TerminalTab;
        };
        SidebarModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SidebarViewModel.CurrentProjectPath))
                RefreshTitle();
            else if (e.PropertyName is nameof(SidebarViewModel.Details) or nameof(SidebarViewModel.IsDashboardSelected))
                RefreshDetails();
        };
        SidebarModel.Dashboard.ChatOf = id => Sessions.Running.FirstOrDefault(running => running.Session.Id == id)?.Chat;
        SidebarModel.Dashboard.WaitReminder = settings.GetNotifyAgainDelay;
        SidebarModel.Dashboard.BriefingModel = () => settings.TurnSummaryModel;
        SidebarModel.Dashboard.Ask = Sessions.AskAsync;
        SidebarModel.Dashboard.Speak = text =>
        {
            if (settings.Announce != AnnounceMode.None)
                Notifications.Announcer.Say(text);
        };
        DashboardPanel.DataContext = SidebarModel.Dashboard;
        Sidebar.DataContext = SidebarModel;
        Sidebar.TypeIntoSession = Sessions.TypeIntoShown;
        SidebarModel.OpenRequested += (_, path) => ShellLauncher.Open(path);
        HAICtor.Sidebar.WaitingTaskbarOverlay.Attach(this, SidebarModel);
        SubagentsModel = new SubagentsPanelViewModel { Stats = Statistics.Session };
        SubagentsView.DataContext = SubagentsModel;
        Sessions.ShownTranscriptChanged += (_, shown) =>
        {
            var path = shown?.Path;
            SubagentsModel.Show(shown?.Snapshot, path);
            Statistics.Session.ShowAsync(path is null ? null : Path.GetFileNameWithoutExtension(path)).Forget();
        };
        RestorePlacement();
        RefreshMenuChecks();
        RefreshTitle();
        // Au démarrage, la zone centrale montre le tableau de bord des sessions.
        SidebarModel.IsDashboardSelected = true;
        RefreshDetails();
        ContentRendered += OnContentRendered;
    }

    /// <summary>
    /// Client HTTP du service d'utilisation du compte, du taux de change et des tarifs des modèles (6 Mo, 10 fois moins
    /// compressés), partagé le temps de l'application.
    /// </summary>
    private static readonly HttpClient UsageHttp =
        new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>Téléchargement des fichiers vocaux (Piper, voix, Vosk) : plusieurs dizaines de Mo.</summary>
    private static readonly HttpClient SpeechHttp = new() { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>Interrogation des limites du compte (fenêtre affichée, toutes les 60 s, fin de réponse).</summary>
    private readonly AccountUsagePoller _usagePoller;

    /// <summary>Mémoire vive à droite de la barre d'état.</summary>
    private readonly RamMonitor _ram;

    private RamWindow? _ramWindow;

    /// <summary>Élément qui avait le focus avant la réduction, rendu à la restauration.</summary>
    private IInputElement? _focusBeforeMinimize;

    /// <summary>
    /// Fenêtre réduite : contenu masqué, ce qui arrête les animations en boucle (conditionnées à IsVisible) et tout
    /// redessin. Restaurée : contenu réaffiché et focus rendu.
    /// </summary>
    private void PauseAnimationsWhileMinimized()
    {
        if (Content is not UIElement root)
            return;
        if (WindowState == WindowState.Minimized)
        {
            if (root.Visibility != Visibility.Visible)
                return;
            _focusBeforeMinimize = FocusManager.GetFocusedElement(this);
            root.Visibility = Visibility.Hidden;
            return;
        }
        if (root.Visibility == Visibility.Visible)
            return;
        root.Visibility = Visibility.Visible;
        if (_focusBeforeMinimize is UIElement focused)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => focused.Focus());
        _focusBeforeMinimize = null;
    }

    /// <summary>Détail de la mémoire, une seule fenêtre à la fois, ramenée au premier plan si elle est ouverte.</summary>
    private void ShowRamWindow()
    {
        if (_ramWindow is { IsLoaded: true })
        {
            _ramWindow.BringToFront();
            return;
        }
        _ramWindow = new RamWindow(_ram.History);
        _ramWindow.Show();
    }

    /// <summary>Barre latérale : la zone centrale s'abonne à ses demandes de lancement et d'arrêt de session.</summary>
    public SidebarViewModel SidebarModel { get; }

    /// <summary>Sessions actives et leur terminal, affiché dans la zone centrale.</summary>
    internal SessionManager Sessions { get; }

    /// <summary>Notifications Windows des sessions qui attendent l'utilisateur.</summary>
    internal WaitingNotifications Notifications { get; }

    /// <summary>Fichiers de l'annonce vocale et du mot clé.</summary>
    internal SpeechFiles SpeechFiles { get; }

    /// <summary>Téléchargement des fichiers vocaux, partagé avec les Paramètres.</summary>
    internal SpeechDownload SpeechDownload { get; }

    /// <summary>Rappels programmés : bandeau, cloche de la barre de menu et onglet Rappels des Paramètres.</summary>
    internal ReminderScheduler Reminders { get; }

    private readonly ReminderRinger _ringer;

    private readonly BellSound _bell = new();
    private readonly DictationSounds _dictationSounds;

    /// <summary>Cloche de la barre de menu, affichée tant qu'un rappel actif reste à venir.</summary>
    private void RefreshRemindersItem() =>
        RemindersItem.Visibility = Reminders.Next is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Info-bulle de la cloche : prochain rappel, dans la langue du moment.</summary>
    private void OnRemindersToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (Reminders.Next is not { Due: { } due } next)
        {
            e.Handled = true;
            return;
        }
        RemindersItem.ToolTip = Localizer.Instance.Format("Next reminder: {0}", $"{ReminderText.Moment(due, Reminders.Zone)} - {next.FirstLine}");
    }

    private void OnRemindersClick(object sender, RoutedEventArgs e) => ShowSettings(showReminders: true);

    /// <summary>Barre d'état : jauges des limites de 5 h et de la semaine.</summary>
    public UsageBarViewModel UsageModel { get; }

    /// <summary>Onglet Sous-agents du volet droit : sous-agents et statistiques de la session affichée.</summary>
    public SubagentsPanelViewModel SubagentsModel { get; }

    /// <summary>Statistiques d'utilisation : base, indexation des .jsonl, limites estimées, taux dollar / euro.</summary>
    internal StatisticsService Statistics { get; }

    /// <summary>Fenêtre Statistiques, une seule à la fois.</summary>
    private readonly StatisticsOpener _statistics;
    private readonly SidebarContentSearch _contentSearch;

    /// <summary>Double-clic sur une session de la fenêtre Statistiques : elle s'affiche dans la fenêtre principale.</summary>
    private void OpenStatisticsSession(Guid sessionId)
    {
        SidebarModel.Select(sessionId);
        this.BringToFront();
    }

    private void OnStatisticsClick(object sender, RoutedEventArgs e) => _statistics.Show();

    private void OnRamUsageClick(object sender, RoutedEventArgs e) => ShowRamWindow();

    /// <summary>Clic sur une image du fil : affichée en grand dans la visionneuse de la fenêtre.</summary>
    private void OnImageViewRequest(object sender, RoutedEventArgs e)
    {
        var request = (Chat.ImageViewRequestEventArgs)e;
        request.Handled = true;
        ImageViewer.Show(request.Path, request.Gallery);
    }

    /// <summary>
    /// Fichier cliqué dans le fil (Markdown, CSV, PDF, HTML...) : aperçu dans l'onglet "Fichiers" de la session
    /// affichée, volet droit déplié.
    /// </summary>
    private void OnFilePreviewRequest(object sender, RoutedEventArgs e)
    {
        if (Sessions.ShownSession?.Files is not { } files)
            return;
        e.Handled = true;
        FoldRightPanel(false);
        RightPanel.SelectedItem = FilesTab;
        files.Open(((Panels.FilePreviewRequestEventArgs)e).Path);
    }

    /// <summary>Titre "HAICtor - chemin du projet courant", aussi affiché dans la barre des tâches.</summary>
    private void RefreshTitle() =>
        Title = SidebarModel.CurrentProjectPath is { } project ? $"HAICtor - {project}" : "HAICtor";

    /// <summary>
    /// Fiche de l'élément sélectionné ou tableau de bord à la place de la zone de session. La zone est seulement masquée
    /// (sa taille est gardée) : le terminal reste en place et la session continue de tourner.
    /// </summary>
    private void RefreshDetails()
    {
        var dashboard = SidebarModel.IsDashboardSelected;
        DetailsPanel.Model = SidebarModel.Details;
        DashboardPanel.Visibility = dashboard ? Visibility.Visible : Visibility.Collapsed;
        SessionArea.Visibility = SidebarModel.Details is null && !dashboard ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Position, taille et agrandissement de la fenêtre gardés d'un lancement à l'autre.</summary>
    private readonly WindowPlacementKeeper _placement;
    private readonly Chat.DictationShortcutKey _dictationKey = new();

    private void RestorePlacement()
    {
        _placement.Restore();
        SidebarColumn.Width = new GridLength(Math.Max(SidebarColumn.MinWidth, _settings.SidebarWidth));
        RightPanelColumn.Width = new GridLength(Math.Max(RightPanelColumn.MinWidth, _settings.RightPanelWidth));
        FoldRightPanel(_settings.RightPanelCollapsed);
    }

    /// <summary>
    /// Replie le volet droit en une bande fine (le terminal du volet est alors masqué), ou le déplie à sa largeur
    /// gardée dans les réglages.
    /// </summary>
    private void FoldRightPanel(bool folded)
    {
        if (folded && !_settings.RightPanelCollapsed && RightPanelColumn.ActualWidth > 0)
            _settings.RightPanelWidth = RightPanelColumn.ActualWidth;
        _settings.RightPanelCollapsed = folded;
        RightPanelColumn.MinWidth = folded ? 0 : 200;
        RightPanelColumn.Width = folded ? GridLength.Auto : new GridLength(Math.Max(200, _settings.RightPanelWidth));
        var panel = folded ? Visibility.Collapsed : Visibility.Visible;
        RightPanel.Visibility = panel;
        FoldButton.Visibility = panel;
        RightSplitter.Visibility = panel;
        UnfoldBand.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        ShellPanel.IsShown = !folded && RightPanel.SelectedItem == TerminalTab;
    }

    private void OnFoldClick(object sender, RoutedEventArgs e) => FoldRightPanel(true);

    private void OnUnfoldClick(object sender, RoutedEventArgs e) => FoldRightPanel(false);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _placement.ApplyOnSourceInitialized();
    }

    private void SavePlacement()
    {
        _placement.Save();
        _settings.SidebarWidth = SidebarColumn.ActualWidth;
        if (!_settings.RightPanelCollapsed)
            _settings.RightPanelWidth = RightPanelColumn.ActualWidth;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (WindowShortcuts.Handle(e.Key, Keyboard.Modifiers, SidebarModel, Sidebar.FocusSearch,
                () => (SessionHost.Content as Chat.SessionView)?.ShownChat?.OpenSearch() ?? false)
            || _dictationKey.KeyDown(e.Key, e.IsRepeat, (SessionHost.Content as Chat.SessionView)?.ShownChat))
            e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (_dictationKey.KeyUp(e.Key))
            e.Handled = true;
        base.OnPreviewKeyUp(e);
    }

    /// <summary>HAICtor quitté pendant l'appui sur le raccourci de la dictée : l'enregistrement s'arrête.</summary>
    protected override void OnDeactivated(EventArgs e)
    {
        _dictationKey.Release();
        base.OnDeactivated(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Fermeture par l'utilisateur : les sessions au travail ne sont pas coupées sans son accord. Une mise à jour
        // l'a déjà eu (UpdateService.PendingInstaller).
        if (UpdateService.PendingInstaller is null && Sessions.WorkingSessions() is { Count: > 0 } working
            && !(AppRestart.Requested ? WorkingSessionsDialog.ConfirmRestart(working) : WorkingSessionsDialog.ConfirmClose(working)))
        {
            AppRestart.Requested = false;
            e.Cancel = true;
            return;
        }
        if (IsLoaded)
            SavePlacement();
        _settings.Save(_paths);
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _ringer.Dispose();
        ClaudeCodeWatch.Dispose();
        Reminders.Dispose();
        _bell.Dispose();
        WakeWord.Dispose();
        Supervisor.Dispose();
        _dictationSounds.Dispose();
        SpeechDownload.Dispose();
        _usagePoller.Dispose();
        _ram.Dispose();
        _ramWindow?.Close();
        UsageModel.Dispose();
        _contentSearch.Dispose();
        Sessions.CodexPlanRead -= Statistics.Gauges.RecordCodex;
        Statistics.Dispose();
        SessionRequests.Dispose();
        Notifications.Dispose();
        ClaudeApp.Dispose();
        // Redémarrage (mise à jour ou menu Fichier) : les questions en attente seront reposées et le texte non envoyé remis au démarrage suivant.
        if (UpdateService.PendingInstaller is not null || AppRestart.Requested)
            Sessions.KeepForRestart();
        Sessions.Dispose();
        SidebarModel.Dispose();
        _commonSource?.Dispose();
        _sync?.Dispose();
        base.OnClosed(e);
    }

    private void RefreshMenuChecks()
    {
        ThemeSystemItem.IsChecked = _settings.Theme == ThemeChoice.System;
        ThemeLightItem.IsChecked = _settings.Theme == ThemeChoice.Light;
        ThemeDarkItem.IsChecked = _settings.Theme == ThemeChoice.Dark;
        LanguageSystemItem.IsChecked = _settings.Language == LanguageChoice.System;
        LanguageEnglishItem.IsChecked = _settings.Language == LanguageChoice.English;
        LanguageFrenchItem.IsChecked = _settings.Language == LanguageChoice.French;
        ChangesTabItem.IsChecked = _settings.ShowChangesTab;
        RefreshChangesTab();
    }

    /// <summary>
    /// Onglet Modifications affiché ou masqué selon le réglage. Masqué, il n'a plus de modèle : ni surveillance du
    /// dossier ni lecture git. S'il était ouvert, le volet passe au premier onglet.
    /// </summary>
    private void RefreshChangesTab()
    {
        var show = _settings.ShowChangesTab;
        if (!show && RightPanel.SelectedItem == ChangesTab)
            RightPanel.SelectedIndex = 0;
        ChangesTab.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ChangesPanel.Model = show ? Sessions.ShownSession?.Changes : null;
    }

    private void OnChangesTabClick(object sender, RoutedEventArgs e)
    {
        _settings.ShowChangesTab = ChangesTabItem.IsChecked;
        _settings.Save(_paths);
        RefreshMenuChecks();
    }

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        _settings.Theme = Enum.Parse<ThemeChoice>((string)((MenuItem)sender).Tag);
        _themeManager.Apply(_settings.Theme);
        _settings.Save(_paths);
        RefreshMenuChecks();
    }

    private void OnLanguageClick(object sender, RoutedEventArgs e)
    {
        _settings.Language = Enum.Parse<LanguageChoice>((string)((MenuItem)sender).Tag);
        Localizer.Instance.SetLanguage(_settings.Language);
        _settings.Save(_paths);
        RefreshMenuChecks();
        WakeWord.Restart();
    }

    private void OnOpenLogClick(object sender, RoutedEventArgs e) => ShellLauncher.Open(Log.Current?.TodayFile ?? _paths.LogsDirectory);

    private void OnOpenLogFolderClick(object sender, RoutedEventArgs e) => ShellLauncher.Open(_paths.LogsDirectory);

    private void OnAboutClick(object sender, RoutedEventArgs e) => AboutContent.CreateDialog().ShowModal();

    private void OnGlobalMemoryClick(object sender, RoutedEventArgs e) => 
        Panels.MemoryPanel.ShowGlobal(Core.Providers.Common.CommonSource.ForProfile(_paths.UserProfile));

    /// <summary>Recherche et installation des mises à jour.</summary>
    internal UpdateService Updates { get; } = new();

    private void OnCheckForUpdatesClick(object sender, RoutedEventArgs e) => Updates.CheckAsync(manual: true, _settings.IncludeTestVersions).Forget();

    private void OnSettingsClick(object sender, RoutedEventArgs e) => ShowSettings(showReminders: false);

    /// <summary>Commandes de la session affichée (son projet), ou seulement personnelles et de plugins sans session.</summary>
    private Core.Chat.QuickActions.CustomCommandManager CreateCommandManager() =>
        (SessionHost.Content as Chat.SessionView)?.Chat is { } chat
            ? chat.QuickActions.CreateManager()
            : new(TranscriptLocator.ConfigDirectory(), null, Core.Chat.QuickActions.PluginRepository.Current);

    /// <summary>Fenêtre Paramètres, ouverte sur l'onglet Rappels depuis la cloche. Les rappels sont enregistrés aussitôt.</summary>
    private void ShowSettings(bool showReminders)
    {
        using var reminders = new RemindersViewModel(Reminders, ReminderFormView.Edit, _dialogs);
        using var accounts = new Core.Accounts.AccountsViewModel(Accounts.AccountsDialog.CreateClaudeAuth(), null, Accounts.AccountsDialog.AgentAuths());
        FollowAccounts(accounts);
        var extensions = Extensions.ExtensionsView.CreateModel();
        extensions.PluginsChanged += (_, _) => Sessions.Plugins.ReloadAll();
        var content = new SettingsContent(_settings, new StartupRegistration(), _sync, reminders, extensions,
            new Core.Chat.QuickActions.CustomCommandsViewModel(CreateCommandManager), accounts,
            SpeechDownload, _commonSource);
        content.PrerequisitesButton.Click += (_, _) =>
            Prerequisites.Show().Closed += (_, _) => content.RefreshPrerequisiteUpdatesBox();
        if (content.CreateDialog(showReminders).ShowModal() != 0)
        {
            // Taille de la fenêtre gardée même après Annuler : seul ce réglage a changé.
            _settings.Save(_paths);
            return;
        }
        try
        {
            content.Apply();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _dialogs.ShowError(Localizer.Instance["Options"],
                Localizer.Instance.Format("Could not change the start with Windows setting: {0}", ex.Message));
        }
        _settings.Save(_paths);
        ClaudeApp.Refresh();
        Core.Sessions.ModelCatalog.SetDefault(_settings.NewSessionOptions.Model);
        ClaudeCodeWatch.OnSettingChangedAsync().Forget();
        WakeWord.Restart();
        Supervisor.OnPlan(Sessions.CodexPlan.Current);
    }

    /// <summary>
    /// Compte connecté : jauges du forfait relues tout de suite (et modèles de l'agent, sessions de Codex). Déconnecté :
    /// jauges masquées.
    /// </summary>
    private void FollowAccounts(Core.Accounts.AccountsViewModel accounts)
    {
        AccountsDialog.Follow(accounts, (provider, connected) =>
        {
            Sessions.OnAccountRead(provider, connected);
            if (connected && provider == Core.Model.SessionProvider.Mistral && !Core.Sessions.ModelCatalog.HasMistral)
                HAICtor.Sessions.MistralModels.ReadAsync().Forget();
        });
        accounts.ClaudeDisconnected += (_, _) => Sessions.Usage.Clear();
    }

    /// <summary>Alerte de changement de Claude Code : inactive tant que le réglage est décoché.</summary>
    private Core.ClaudeCode.ClaudeCodeWatch ClaudeCodeWatch { get; }

    private Core.ClaudeCode.ClaudeCodeWatch CreateClaudeCodeWatch()
    {
        var tools = Core.Prerequisites.ExternalTools.Shared;
        var check = new Core.ClaudeCode.ClaudeCodeHealthCheck(
            new Core.Extensions.ClaudeExtensions(tools.Runner, tools.Claude, tools.PathVariable),
            Core.Transcripts.TranscriptLocator.ProjectsRoot(),
            Path.Combine(AppContext.BaseDirectory, Core.Relay.RelayFiles.ExecutableName));
        return new Core.ClaudeCode.ClaudeCodeWatch(Core.ClaudeCode.FormatDrift.Shared, Core.ClaudeCode.ClaudeCodeVersion.Shared,
            () => _settings.WarnWhenClaudeCodeChanges, () => check.RunAsync());
    }

    /// <summary>Lit la version de Claude Code, puis lance le contrôle de santé si l'alerte est activée.</summary>
    private async Task StartClaudeCodeWatchAsync()
    {
        try
        {
            await Core.ClaudeCode.ClaudeCodeVersion.Shared.DetectAsync(Core.Prerequisites.ExternalTools.Shared);
            await ClaudeCodeWatch.RunCheckAsync();
        }
        catch (Exception exception)
        {
            Log.Warning("Démarrage de l'alerte de Claude Code en échec", exception);
        }
    }

    /// <summary>Fenêtre des prérequis (menu Outils, fenêtre Options, vérification au démarrage).</summary>
    internal PrerequisitesOpener Prerequisites { get; }

    private async void OnContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnContentRendered;
        try
        {
            _ringer.Start();
            var source = Core.Providers.Common.CommonSourceManager.Create(_paths, TranscriptLocator.ConfigDirectory());
            _commonPlugins = ConfigSyncSetup.CreateCommonPlugins(_paths, source, () => _sync?.Account);
            var plugins = new Core.Providers.Common.Plugins.CommonPluginsViewModel(_commonPlugins,
                new(source.Source, TranscriptLocator.ProjectsRoot()), source.Source, _dialogs,
                () => _store.Workspace.AllProjects().Select(project => (project.Name, project.Folder)), () =>
                {
                    Sessions.Plugins.ReloadAll();
                    _sync?.SourceChangedAsync().Forget();
                });
            _commonSource = new(source, _dialogs, OpenProposalSession, () => _sync?.SourceChangedAsync().Forget(), plugins);
            _commonSource.Start();
            _sync = ConfigSyncSetup.Create(_paths, _settings, ApplySyncedSettings, _store, () => SidebarModel.Rebuild(), Reminders, source);
            Core.Chat.QuickActions.PluginRepository.Current = ConfigSyncSetup.CreatePlugins(_paths);
            Core.Chat.QuickActions.PluginRepository.Current.Shared = _commonPlugins;
            StartSyncAsync(_sync, plugins).Forget();
            ClaudeApp.Start();
            SessionRequests.Start();
            StartClaudeCodeWatchAsync().Forget();
            // Déplacements enregistrés avant la dernière fermeture : faits avant toute reprise.
            await Sessions.Moves.ProcessPendingMovesAsync();
            Sessions.AskAgainAfterUpdate();
            _folderRequestsReady = true;
            OpenRequestedFolders();
            _usagePoller.Start();
            _ram.Start();
            Sessions.MistralReading.Start();
            Sessions.CodexReading.Start();
            Statistics.Start();
            WakeWord.Restart();
            // Annonce ou mot clé activé sur un autre poste (réglages synchronisés) : fichiers vocaux téléchargés ici aussi.
            SpeechDownload.InstallAsync(SpeechDownload.Missing(_settings, Localizer.Instance.IsFrench)).Forget();
            HAICtor.Sessions.MistralModels.ReadAsync().Forget();
            await AccountsDialog.CheckAtStartupAsync(_sync, () => IsVisible, FollowAccounts, Prerequisites.CheckAtStartupAsync());
        }
        catch (Exception exception)
        {
            // La fenêtre reste utilisable, sans les services qui n'ont pas pu démarrer.
            Log.Error("Démarrage des services en échec", exception);
        }
    }

    /// <summary>Sessions ouvertes et fermées à la demande d'autres logiciels (TwinCATPlus...).</summary>
    private SessionRequestService SessionRequests { get; }

    /// <summary>Sessions prêtes à être lancées (déplacements en attente faits) : dossiers demandés traités.</summary>
    private bool _folderRequestsReady;

    private bool _openingFolders;

    /// <summary>
    /// Session ouverte dans chaque dossier demandé par le menu contextuel de l'Explorateur (<see cref="FolderRequests"/>),
    /// une question à la fois.
    /// </summary>
    internal void OpenRequestedFolders()
    {
        if (!_folderRequestsReady || _openingFolders)
            return;
        _openingFolders = true;
        try
        {
            var requests = new Core.Requests.FolderRequests(_paths.FolderRequestsDirectory);
            for (var folders = requests.Take(); folders.Count > 0; folders = requests.Take())
            {
                foreach (var folder in folders)
                {
                    Log.Info($"Session demandée par l'Explorateur : {folder}");
                    SidebarModel.OpenFolder(folder);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Dossiers demandés par l'Explorateur illisibles", exception);
        }
        finally
        {
            _openingFolders = false;
        }
    }

    /// <summary>Sessions partagées avec l'onglet Code de l'application Claude.</summary>
    private ClaudeAppWatcher ClaudeApp { get; }

    /// <summary>Synchronisation des réglages par GitHub, prête une fois la fenêtre affichée.</summary>
    private ConfigSyncViewModel? _sync;

    /// <summary>Source commune des consignes des agents, prête une fois la fenêtre affichée.</summary>
    private Core.Providers.Common.CommonSourceViewModel? _commonSource;

    /// <summary>Plugins de la source commune, prêts une fois la fenêtre affichée.</summary>
    private Core.Providers.Common.Plugins.CommonPlugins? _commonPlugins;

    /// <summary>Réglages d'abord : les choix de plugins d'un autre poste arrivent avec eux.</summary>
    private static async Task StartSyncAsync(ConfigSyncViewModel sync, Core.Providers.Common.Plugins.CommonPluginsViewModel plugins)
    {
        await sync.StartAsync();
        await plugins.StartAsync();
    }

    /// <summary>Session qui propose le découpage des consignes, ouverte comme sur demande d'un autre logiciel.</summary>
    private void OpenProposalSession(string folder, string prompt) =>
        SessionRequests.Open(new(folder, Localizer.Instance["Common source of the agents"], "HAICtor", "", prompt));

    private readonly WorkspaceStore _store;

    /// <summary>Réglages de HAICtor reçus d'un autre poste : thème, langue et menus suivent, puis ils sont enregistrés.</summary>
    private void ApplySyncedSettings()
    {
        _themeManager.Apply(_settings.Theme);
        Localizer.Instance.SetLanguage(_settings.Language);
        RefreshMenuChecks();
        Core.Sessions.ModelCatalog.SetDefault(_settings.NewSessionOptions.Model);
        _settings.Save(_paths);
        WakeWord.Restart();
    }

    private void OnPrerequisitesClick(object sender, RoutedEventArgs e) => Prerequisites.Show();

    private void OnPrerequisiteUpdatesClick(object sender, RoutedEventArgs e) => Prerequisites.ShowStartupUpdates();

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        AppRestart.Requested = true;
        Close();
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();
}
