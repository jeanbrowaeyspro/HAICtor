using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using HAICtor.Accounts;
using HAICtor.Chat;
using HAICtor.Core.Accounts;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Compaction;
using HAICtor.Core.Extensions;
using HAICtor.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Reminders;
using HAICtor.Core.Requests;
using HAICtor.Core.Sessions;
using HAICtor.Core.Speech;
using HAICtor.Core.Settings;
using HAICtor.Core.Stats;
using HAICtor.Core.Sync;
using HAICtor.Reminders;
using HAICtor.Settings;
using HAICtor.Sync;

namespace HAICtor.Dialogs;

/// <summary>
/// Fenêtre Paramètres : démarrage avec Windows (registre), recherche des mises à jour au démarrage (versions
/// d'essai comprises ou non), notification des sessions en attente, compactage automatique et son seuil, mode de
/// permission, modèle et effort des nouvelles sessions (settings.json), accès à l'écran des prérequis, onglet des
/// rappels programmés, onglet du compte Claude de Claude Code, onglet de synchronisation des réglages par GitHub, onglet des plugins, skills et connecteurs.
/// </summary>
public sealed partial class SettingsContent
{
    private readonly AppSettings _settings;
    private readonly StartupRegistration _startup;

    private readonly ConfigSyncViewModel? _sync;

    private readonly RemindersViewModel? _reminders;

    private readonly ExtensionsViewModel? _extensions;

    private readonly CustomCommandsViewModel? _commands;

    private readonly Func<Task<ExchangeRate?>>? _readExchangeRate;

    private readonly AccountsViewModel? _accounts;

    /// <summary>Taux lu en ligne pendant l'ouverture des Paramètres, gardé avec sa date s'il n'est pas retouché.</summary>
    private ExchangeRate? _onlineRate;

    /// <param name="sync">Synchronisation des réglages, null pour ne pas afficher son onglet.</param>
    /// <param name="reminders">Rappels programmés, null pour ne pas afficher leur onglet.</param>
    /// <param name="extensions">Plugins, skills et connecteurs, null pour ne pas afficher leur onglet.</param>
    /// <param name="readExchangeRate">Lecture du taux dollar / euro du jour, null pour masquer le bouton.</param>
    /// <param name="commands">Commandes personnalisées de la session affichée, null pour ne pas afficher leur onglet.</param>
    /// <param name="accounts">Compte Claude de Claude Code, null pour ne pas afficher l'onglet Connexions.</param>
    /// <param name="speech">Fichiers vocaux et leur téléchargement, null pour désactiver "Écouter" et le téléchargement.</param>
    public SettingsContent(AppSettings settings, StartupRegistration startup, ConfigSyncViewModel? sync = null,
        RemindersViewModel? reminders = null, ExtensionsViewModel? extensions = null,
        Func<Task<ExchangeRate?>>? readExchangeRate = null, CustomCommandsViewModel? commands = null,
        AccountsViewModel? accounts = null, SpeechDownload? speech = null)
    {
        _accounts = accounts;
        _commands = commands;
        _readExchangeRate = readExchangeRate;
        _sync = sync;
        _reminders = reminders;
        _extensions = extensions;
        _settings = settings;
        _startup = startup;
        StartWithWindowsBox = new CheckBox
        {
            Content = Localizer.Instance["Start HAICtor with Windows"],
            IsChecked = startup.IsEnabled,
        };
        CheckForUpdatesBox = new CheckBox
        {
            Content = Localizer.Instance["Check for updates at startup"],
            IsChecked = settings.CheckForUpdatesAtStartup,
            Margin = new Thickness(0, 12, 0, 0),
        };
        IncludeTestVersionsBox = new CheckBox
        {
            Content = Localizer.Instance["Include test versions"],
            IsChecked = settings.IncludeTestVersions,
            Margin = new Thickness(0, 12, 0, 0),
        };
        CheckPrerequisiteUpdatesBox = new CheckBox
        {
            Content = Localizer.Instance["Check for prerequisite updates at startup"],
            IsChecked = settings.CheckPrerequisiteUpdatesAtStartup,
            Margin = new Thickness(0, 12, 0, 0),
        };
        NotifyWhenSessionWaitsBox = new CheckBox
        {
            Content = Localizer.Instance["Notify me when a session is waiting for me"],
            IsChecked = settings.NotifyWhenSessionWaits,
            Margin = new Thickness(0, 12, 0, 0),
        };
        RegisterSessionsInClaudeAppBox = new CheckBox
        {
            Content = Localizer.Instance["Show HAICtor sessions in the Claude app"],
            IsChecked = settings.RegisterSessionsInClaudeApp,
            Margin = new Thickness(0, 12, 0, 0),
        };
        ShowThinkingBox = new CheckBox
        {
            Content = Localizer.Instance["Show the agent's thinking in the chat"],
            IsChecked = settings.ShowThinking,
            Margin = new Thickness(0, 12, 0, 0),
        };
        WarnWhenClaudeCodeChangesBox = new CheckBox
        {
            Content = Localizer.Instance["Warn when Claude Code changes"],
            IsChecked = settings.WarnWhenClaudeCodeChanges,
            Margin = new Thickness(0, 12, 0, 0),
        };
        HardwareRenderingBox = new CheckBox
        {
            Content = Localizer.Instance["Draw with the graphics card (at next startup)"],
            IsChecked = settings.HardwareRendering,
            Margin = new Thickness(0, 12, 0, 0),
        };
        AutoCompactBox = new CheckBox
        {
            Content = Localizer.Instance["Compact sessions in the background when the context reaches"],
            IsChecked = settings.AutoCompact,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutoCompactThresholdBox = ShortBox(settings.GetAutoCompact().Threshold.ToString(CultureInfo.InvariantCulture));
        AutoCompactThresholdBox.Margin = new Thickness(8, 0, 4, 0);
        var autoCompact = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        autoCompact.Children.Add(AutoCompactBox);
        autoCompact.Children.Add(AutoCompactThresholdBox);
        autoCompact.Children.Add(new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center });
        var options = settings.NewSessionOptions;
        PermissionModeBox = ChoiceBox(SessionCommands.PermissionModes, options.PermissionMode);
        ModelBox = ChoiceBox(SessionCommands.Models, options.Model);
        EffortBox = ChoiceBox(SessionCommands.Efforts, options.Effort);
        TurnSummaryModelBox = ChoiceBox(TurnSummarizer.ModelChoices, settings.TurnSummaryModel);
        WaitReminderBox = ShortBox(Math.Max(0, settings.NotifyAgainAfterMinutes).ToString(CultureInfo.InvariantCulture));
        SleepAfterBox = ShortBox(Math.Max(0, settings.SleepIdleSessionsAfterMinutes).ToString(CultureInfo.InvariantCulture));
        SleepAfterBox.Margin = new Thickness(8, 0, 4, 0);
        var sleepAfter = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        sleepAfter.Children.Add(new TextBlock { Text = Localizer.Instance["Put an idle session to sleep after"], VerticalAlignment = VerticalAlignment.Center });
        sleepAfter.Children.Add(SleepAfterBox);
        sleepAfter.Children.Add(new TextBlock { Text = Localizer.Instance["min (0 = never)"], VerticalAlignment = VerticalAlignment.Center });
        SleepSkipsRemoteControlBox = new CheckBox
        {
            Content = Localizer.Instance["Never put a session in Remote Control to sleep"],
            IsChecked = settings.SleepSkipsRemoteControl,
            Margin = new Thickness(24, 8, 0, 0),
        };
        PrerequisitesButton = new Button
        {
            Content = Localizer.Instance["Prerequisites..."],
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 120,
            Margin = new Thickness(0, 24, 0, 0),
        };
        Panel = new StackPanel { MinWidth = 360 };
        Panel.Children.Add(StartWithWindowsBox);
        Panel.Children.Add(CheckForUpdatesBox);
        Panel.Children.Add(IncludeTestVersionsBox);
        Panel.Children.Add(CheckPrerequisiteUpdatesBox);
        Panel.Children.Add(NotifyWhenSessionWaitsBox);
        Panel.Children.Add(ShowThinkingBox);
        Panel.Children.Add(ResumeMessageRow());
        Panel.Children.Add(autoCompact);
        Panel.Children.Add(sleepAfter);
        Panel.Children.Add(SleepSkipsRemoteControlBox);
        Panel.Children.Add(RegisterSessionsInClaudeAppBox);
        Panel.Children.Add(WarnWhenClaudeCodeChangesBox);
        Panel.Children.Add(HardwareRenderingBox);
        Panel.Children.Add(SessionRequestsSection());
        Panel.Children.Add(NewSessionsSection());
        Panel.Children.Add(DictationSection());
        Panel.Children.Add(DashboardSection());
        Panel.Children.Add(AnnounceSection(speech));
        Panel.Children.Add(ExchangeRateSection());
        Panel.Children.Add(PrerequisitesButton);
    }

    /// <summary>Ligne du message du bouton Reprendre, vide pour reprendre sans message.</summary>
    private StackPanel ResumeMessageRow()
    {
        ResumeMessageBox = new TextBox
        {
            Text = _settings.GetResumeMessage(),
            Width = 190,
            Margin = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        row.Children.Add(new TextBlock { Text = Localizer.Instance["Resume button message"], VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(ResumeMessageBox);
        row.Children.Add(new TextBlock { Text = Localizer.Instance["(empty = none)"], VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>Message du bouton Reprendre, vide pour aucun.</summary>
    public TextBox ResumeMessageBox { get; private set; } = null!;

    /// <summary>Rubrique "Nouvelles sessions" : mode de permission, modèle et effort par défaut, mêmes choix que la barre de session.</summary>
    private Grid NewSessionsSection()
    {
        var grid = new Grid { Margin = new Thickness(0, 24, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var title = new TextBlock { Text = Localizer.Instance["New sessions"], FontWeight = FontWeights.SemiBold };
        var note = new TextBlock
        {
            Text = Localizer.Instance["Applied when the environment has no choice of its own. A choice made in the session bar is kept by the environment."],
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 4),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        AddRow(grid, title);
        AddRow(grid, note);
        AddRow(grid, PermissionModeBox, "Permission mode");
        AddRow(grid, ModelBox, "Model");
        AddRow(grid, EffortBox, "Effort");
        return grid;
    }

    /// <summary>Rubrique "Dictée" : geste du bouton micro, langue de la dictée, raccourci clavier.</summary>
    private Grid DictationSection()
    {
        var grid = new Grid { Margin = new Thickness(0, 24, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        DictationGestureBox = ChoiceBox(DictationGestures.Choices, _settings.DictationGesture);
        DictationLanguageBox = ChoiceBox(DictationLanguages.Choices, _settings.DictationLanguage);
        DictationShortcutBox = ChoiceBox(DictationKeys.Choices, _settings.DictationShortcut);
        var note = new TextBlock
        {
            Text = Localizer.Instance["The dictation language also sets the language of the agent's replies. It applies to sessions started afterwards."],
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 4),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        AddRow(grid, new TextBlock { Text = Localizer.Instance["Dictation"], FontWeight = FontWeights.SemiBold });
        AddRow(grid, note);
        AddRow(grid, DictationGestureBox, "Microphone button");
        AddRow(grid, DictationLanguageBox, "Language");
        AddRow(grid, DictationShortcutBox, "Keyboard shortcut");
        AddDictationVoiceRows(grid);
        return grid;
    }

    /// <summary>Geste du bouton micro et du raccourci de la dictée.</summary>
    public ComboBox DictationGestureBox { get; private set; } = null!;

    /// <summary>Langue de la dictée.</summary>
    public ComboBox DictationLanguageBox { get; private set; } = null!;

    /// <summary>Touche du raccourci de la dictée, ou aucune.</summary>
    public ComboBox DictationShortcutBox { get; private set; } = null!;

    /// <summary>Rubrique "Sessions demandées par d'autres logiciels" : acceptation des demandes.</summary>
    private StackPanel SessionRequestsSection()
    {
        var section = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
        section.Children.Add(new TextBlock { Text = Localizer.Instance["Sessions requested by other software"], FontWeight = FontWeights.SemiBold });
        AcceptSessionRequestsBox = new CheckBox
        {
            Content = Localizer.Instance["Accept session requests from other software"],
            IsChecked = _settings.AcceptSessionRequests,
            Margin = new Thickness(0, 8, 0, 0),
        };
        section.Children.Add(AcceptSessionRequestsBox);
        return section;
    }

    /// <summary>Accepter les demandes de session d'autres logiciels.</summary>
    public CheckBox AcceptSessionRequestsBox { get; private set; } = null!;

    /// <summary>Rubrique "Tableau de bord" : modèle du résumé de fin de tour, délai de relance d'une attente.</summary>
    private Grid DashboardSection()
    {
        var grid = new Grid { Margin = new Thickness(0, 24, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddRow(grid, new TextBlock { Text = Localizer.Instance["Dashboard"], FontWeight = FontWeights.SemiBold });
        AddRow(grid, TurnSummaryModelBox, "Turn summary model");
        AddRow(grid, WaitReminderBox, "Remind a wait after (min)");
        AddDashboardVoiceRows(grid);
        return grid;
    }

    /// <summary>Rubrique "Statistiques" : taux dollar / euro du coût indicatif, saisi ou lu en ligne (BCE).</summary>
    private StackPanel ExchangeRateSection()
    {
        var section = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
        section.Children.Add(new TextBlock { Text = Localizer.Instance["Statistics"], FontWeight = FontWeights.SemiBold });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(new TextBlock { Text = Localizer.Instance["Euros per dollar"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        ExchangeRateBox = ShortBox(_settings.EurosPerDollar.ToString("0.0000", CultureInfo.CurrentCulture));
        row.Children.Add(ExchangeRateBox);
        ExchangeRateNote = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        ExchangeRateNote.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        ShowRateDate(_settings.ExchangeRateDate);
        if (_readExchangeRate is not null)
        {
            ReadExchangeRateButton = new Button { Content = Localizer.Instance["Read online"], Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(8, 0, 0, 0) };
            ReadExchangeRateButton.Click += async (_, _) => await ReadExchangeRateAsync();
            row.Children.Add(ReadExchangeRateButton);
        }
        row.Children.Add(ExchangeRateNote);
        section.Children.Add(row);
        return section;
    }

    private async Task ReadExchangeRateAsync()
    {
        ReadExchangeRateButton!.IsEnabled = false;
        var rate = await _readExchangeRate!();
        ReadExchangeRateButton.IsEnabled = true;
        if (rate is null)
        {
            ExchangeRateNote.Text = Localizer.Instance["Rate could not be read"];
            return;
        }
        _onlineRate = rate;
        ExchangeRateBox.Text = rate.EurosPerDollar.ToString("0.0000", CultureInfo.CurrentCulture);
        ShowRateDate(rate.Date);
    }

    private void ShowRateDate(DateOnly? date) => ExchangeRateNote.Text = date is { } day
        ? Localizer.Instance.Format("ECB rate of {0}", day.ToString("d", CultureInfo.CurrentCulture))
        : "";

    /// <summary>Taux dollar / euro (euros pour un dollar).</summary>
    public TextBox ExchangeRateBox { get; private set; } = null!;

    /// <summary>Date du taux de la BCE, ou échec de la lecture.</summary>
    public TextBlock ExchangeRateNote { get; private set; } = null!;

    /// <summary>Lecture du taux du jour, absent sans lecteur.</summary>
    public Button? ReadExchangeRateButton { get; private set; }

    /// <summary>Ajoute une ligne à la grille : élément sur toute la largeur, ou libellé traduit puis élément.</summary>
    private static void AddRow(Grid grid, FrameworkElement element, string? label = null)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (label is not null)
        {
            var text = new TextBlock { Text = Localizer.Instance[label], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 12, 0) };
            Grid.SetRow(text, row);
            grid.Children.Add(text);
            Grid.SetColumn(element, 1);
            element.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetColumnSpan(element, 2);
        }
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    /// <summary>
    /// Champ court (nombre) assez large pour que le bouton d'effacement du thème Fluent, affiché pendant la saisie,
    /// laisse la valeur lisible (même largeur que les champs courts des Rappels).
    /// </summary>
    private static TextBox ShortBox(string text) => new()
    {
        Text = text,
        Width = 110,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Liste des choix de la barre de session, libellés traduits, <paramref name="selected"/> choisi (le premier s'il n'y est pas).</summary>
    private static ComboBox ChoiceBox<T>(IReadOnlyList<SessionChoice<T>> choices, T selected)
    {
        var box = new ComboBox { MinWidth = 190, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var choice in choices)
            box.Items.Add(new ComboBoxItem { Content = Localizer.Instance[choice.Label], Tag = choice });
        var index = choices.ToList().FindIndex(choice => EqualityComparer<T>.Default.Equals(choice.Value, selected));
        box.SelectedIndex = Math.Max(index, 0);
        return box;
    }

    /// <summary>Valeur du choix sélectionné dans une liste de <see cref="ChoiceBox"/>.</summary>
    private static T Selected<T>(ComboBox box) => ((SessionChoice<T>)((ComboBoxItem)box.SelectedItem).Tag).Value;

    public StackPanel Panel { get; }

    public CheckBox StartWithWindowsBox { get; }

    public CheckBox CheckForUpdatesBox { get; }

    /// <summary>Proposer aussi les versions d'essai lors de la recherche des mises à jour.</summary>
    public CheckBox IncludeTestVersionsBox { get; }

    public CheckBox CheckPrerequisiteUpdatesBox { get; }

    public CheckBox NotifyWhenSessionWaitsBox { get; }

    /// <summary>Réflexion de Claude affichée dans le chat, repliée.</summary>
    public CheckBox ShowThinkingBox { get; }

    /// <summary>Alerte quand une nouvelle version de Claude Code casse des fonctions de HAICtor.</summary>
    public CheckBox WarnWhenClaudeCodeChangesBox { get; }

    /// <summary>Dessin par la carte graphique plutôt que logiciel, au prochain démarrage.</summary>
    public CheckBox HardwareRenderingBox { get; }

    /// <summary>Compactage en arrière-plan lancé quand le contexte d'une session atteint le seuil.</summary>
    public CheckBox AutoCompactBox { get; }

    /// <summary>Inscrire les sessions de HAICtor dans l'onglet Code de l'application Claude.</summary>
    public CheckBox RegisterSessionsInClaudeAppBox { get; }

    /// <summary>Seuil du compactage automatique (%), ramené entre 10 et 99 ; une saisie invalide garde l'ancien.</summary>
    public TextBox AutoCompactThresholdBox { get; }

    /// <summary>Mode de permission d'une nouvelle session (réglage général).</summary>
    public ComboBox PermissionModeBox { get; }

    /// <summary>Modèle d'une nouvelle session (réglage général).</summary>
    public ComboBox ModelBox { get; }

    /// <summary>Modèle du résumé "Fait / Reste" de fin de tour, ou aucun.</summary>
    public ComboBox TurnSummaryModelBox { get; }

    /// <summary>Délai de relance d'une attente (min), 0 pour jamais.</summary>
    public TextBox WaitReminderBox { get; }

    /// <summary>Inactivité (min) avant la mise en veille d'une session non affichée, 0 pour jamais.</summary>
    public TextBox SleepAfterBox { get; }

    /// <summary>Sessions en Remote Control exclues de la mise en veille.</summary>
    public CheckBox SleepSkipsRemoteControlBox { get; }

    /// <summary>Effort d'une nouvelle session (réglage général).</summary>
    public ComboBox EffortBox { get; }

    /// <summary>Ouvre l'écran des prérequis, qui peut aussi changer la case de leurs mises à jour.</summary>
    public Button PrerequisitesButton { get; }

    /// <summary>Relit la case des mises à jour des prérequis après un passage dans leur écran.</summary>
    public void RefreshPrerequisiteUpdatesBox() =>
        CheckPrerequisiteUpdatesBox.IsChecked = _settings.CheckPrerequisiteUpdatesAtStartup;

    /// <param name="showReminders">Ouvrir sur l'onglet Rappels.</param>
    public HaictorDialog CreateDialog(bool showReminders = false)
    {
        var content = CreateContent(showReminders);
        var dialog = new HaictorDialog(Localizer.Instance["Options"], content, [DialogButton.Ok with { IsCancel = false }, DialogButton.Cancel]);
        if (content is TabControl tabs)
        {
            dialog.KeepSizeAcrossTabs(tabs, _settings.SettingsWindowSize is { } size ? new Size(size.Width, size.Height) : null,
                size => _settings.SettingsWindowSize = new WindowSize(size.Width, size.Height));
            // Après le calcul de la taille, qui passe par chaque onglet : l'onglet Extensions ne lit l'état des
            // connecteurs (quelques secondes) que s'il est vraiment affiché.
            dialog.Loaded += (_, _) =>
            {
                ActivateExtensions(tabs);
                tabs.SelectionChanged += (_, e) =>
                {
                    if (e.OriginalSource == tabs)
                        ActivateExtensions(tabs);
                };
            };
        }
        return dialog;
    }

    private static void ActivateExtensions(TabControl tabs)
    {
        if (tabs.SelectedContent is ExtensionsView view)
            view.Activate();
        else if (tabs.SelectedContent is CustomCommandsView commands)
            commands.Activate();
        else if (tabs.SelectedContent is ScrollViewer { Content: AccountsView accounts })
            accounts.Activate();
    }

    /// <summary>
    /// Réglages généraux seuls, ou en onglet à côté des rappels, de la synchronisation et des extensions. Chaque
    /// onglet défile dans la fenêtre au lieu de l'agrandir, sauf Extensions dont les listes défilent elles-mêmes.
    /// </summary>
    public FrameworkElement CreateContent(bool showReminders = false)
    {
        if (_sync is null && _reminders is null && _extensions is null && _commands is null && _accounts is null)
            return Panel;
        var tabs = new TabControl();
        AddTab(tabs, "General", Scrolling(Panel));
        if (_accounts is not null)
            AddTab(tabs, "Connections", Scrolling(new AccountsView(_accounts)));
        if (_reminders is not null)
        {
            var remindersTab = AddTab(tabs, "Reminders", new RemindersView(_reminders));
            if (showReminders)
                tabs.SelectedItem = remindersTab;
        }
        if (_sync is not null)
            AddTab(tabs, "Synchronization", Scrolling(new ConfigSyncView(_sync)));
        if (_extensions is not null)
            AddTab(tabs, "Extensions", new ExtensionsView(_extensions));
        if (_commands is not null)
            AddTab(tabs, "Commands", new CustomCommandsView(_commands));
        Panel.Margin = new Thickness(0, 12, 0, 0);
        return tabs;
    }

    private static TabItem AddTab(TabControl tabs, string header, FrameworkElement content)
    {
        var tab = new TabItem { Header = Localizer.Instance[header], Content = content };
        tabs.Items.Add(tab);
        return tab;
    }

    private static ScrollViewer Scrolling(FrameworkElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    /// <summary>Enregistre les choix. Lève une exception si le registre refuse le changement.</summary>
    public void Apply()
    {
        _settings.CheckForUpdatesAtStartup = CheckForUpdatesBox.IsChecked == true;
        _settings.IncludeTestVersions = IncludeTestVersionsBox.IsChecked == true;
        _settings.CheckPrerequisiteUpdatesAtStartup = CheckPrerequisiteUpdatesBox.IsChecked == true;
        _settings.NotifyWhenSessionWaits = NotifyWhenSessionWaitsBox.IsChecked == true;
        _settings.TurnSummaryModel = Selected<string>(TurnSummaryModelBox);
        if (int.TryParse(WaitReminderBox.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var reminder))
            _settings.NotifyAgainAfterMinutes = Math.Max(0, reminder);
        if (int.TryParse(SleepAfterBox.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var sleepAfter))
            _settings.SleepIdleSessionsAfterMinutes = Math.Max(0, sleepAfter);
        _settings.SleepSkipsRemoteControl = SleepSkipsRemoteControlBox.IsChecked == true;
        _settings.ShowThinking = ShowThinkingBox.IsChecked == true;
        ChatDisplay.Instance.ShowThinking = _settings.ShowThinking;
        _settings.DictationGesture = Selected<DictationGesture>(DictationGestureBox);
        _settings.DictationLanguage = Selected<string>(DictationLanguageBox);
        _settings.DictationShortcut = Selected<string>(DictationShortcutBox);
        ChatDisplay.Instance.DictationGesture = _settings.DictationGesture;
        ChatDisplay.Instance.DictationShortcut = _settings.DictationShortcut;
        var resumeMessage = ResumeMessageBox.Text.Trim();
        _settings.ResumeMessage = resumeMessage == Localizer.Instance[ChatViewModel.ResumePrompt] ? null : resumeMessage;
        ChatDisplay.Instance.ResumeMessage = _settings.GetResumeMessage();
        _settings.WarnWhenClaudeCodeChanges = WarnWhenClaudeCodeChangesBox.IsChecked == true;
        _settings.HardwareRendering = HardwareRenderingBox.IsChecked == true;
        _settings.AutoCompact = AutoCompactBox.IsChecked == true;
        _settings.RegisterSessionsInClaudeApp = RegisterSessionsInClaudeAppBox.IsChecked == true;
        _settings.AcceptSessionRequests = AcceptSessionRequestsBox.IsChecked == true;
        ApplyVoice();
        _settings.NewSessionOptions = new SessionOptions
        {
            PermissionMode = Selected<PermissionMode>(PermissionModeBox),
            Model = Selected<string>(ModelBox),
            Effort = Selected<string>(EffortBox),
        };
        if (int.TryParse(AutoCompactThresholdBox.Text.Trim().TrimEnd('%'), NumberStyles.Integer, CultureInfo.CurrentCulture, out var threshold))
            _settings.AutoCompactThreshold = Math.Clamp(threshold, AutoCompactSettings.MinimumThreshold, AutoCompactSettings.MaximumThreshold);
        if (double.TryParse(ExchangeRateBox.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var rate) && rate > 0
            && Math.Abs(rate - _settings.EurosPerDollar) > 0.00005)
        {
            _settings.EurosPerDollar = rate;
            _settings.ExchangeRateDate = _onlineRate is { } online && Math.Abs(online.EurosPerDollar - rate) < 0.00005 ? online.Date : null;
        }
        var startWithWindows = StartWithWindowsBox.IsChecked == true;
        if (startWithWindows || _startup.IsEnabled)
            _startup.Set(startWithWindows);
    }
}
