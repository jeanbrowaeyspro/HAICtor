using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using HAICtor.Audio;
using HAICtor.Core.Localization;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;

namespace HAICtor.Dialogs;

/// <summary>
/// Réglages de la voix : sons et mot clé de la dictée, risque et suggestion du tableau de bord, rubrique "Annonce vocale"
/// (mode, voix, volume, essai, téléchargement des fichiers vocaux à l'activation).
/// </summary>
public sealed partial class SettingsContent
{
    /// <summary>Modes de l'annonce vocale.</summary>
    internal static readonly IReadOnlyList<SessionChoice<AnnounceMode>> AnnounceChoices =
    [
        new(AnnounceMode.None, "None"),
        new(AnnounceMode.Waits, "Waits only"),
        new(AnnounceMode.WaitsAndTurnEnds, "Waits and turn ends"),
    ];

    /// <summary>Phrase lue par le bouton "Écouter".</summary>
    internal const string ListenSample = "This is how HAICtor tells you that a session is waiting for you.";

    private SpeechDownload? _download;
    private PiperSpeech? _listen;

    public CheckBox DictationSoundsBox { get; private set; } = null!;

    /// <summary>Volume des sons de la dictée ; le son de début est rejoué à chaque réglage.</summary>
    public Slider DictationSoundsVolumeBox { get; private set; } = null!;

    private DictationSounds? _soundsPreview;

    public CheckBox WakeWordBox { get; private set; } = null!;

    public TextBox WakeWordTextBox { get; private set; } = null!;

    /// <summary>Mots du mot clé que la reconnaissance ne connaît pas, affichés sous le mot clé.</summary>
    public TextBlock WakeWordError { get; private set; } = null!;

    public Slider WakeWordSensitivityBox { get; private set; } = null!;

    public CheckBox VoiceSendBox { get; private set; } = null!;

    public CheckBox SummaryRiskBox { get; private set; } = null!;

    public CheckBox SummarySuggestionBox { get; private set; } = null!;

    public ComboBox AnnounceBox { get; private set; } = null!;

    public ComboBox AnnounceVoiceBox { get; private set; } = null!;

    public Slider AnnounceVolumeBox { get; private set; } = null!;

    public Button ListenButton { get; private set; } = null!;

    /// <summary>Avancement et état du téléchargement des fichiers vocaux.</summary>
    public ProgressBar SpeechProgress { get; private set; } = null!;

    public TextBlock SpeechStatus { get; private set; } = null!;

    /// <summary>Relance du téléchargement après un échec.</summary>
    public Button RetryButton { get; private set; } = null!;

    /// <summary>Lignes de la dictée : sons et leur volume, réveil par mot clé, mot clé, sensibilité, envoi à la voix.</summary>
    private void AddDictationVoiceRows(Grid grid)
    {
        DictationSoundsBox = Check("Dictation start and end sounds", _settings.DictationSounds);
        DictationSoundsVolumeBox = PercentSlider(_settings.DictationSoundsVolume);
        DictationSoundsVolumeBox.SetBinding(UIElement.IsEnabledProperty,
            new Binding(nameof(CheckBox.IsChecked)) { Source = DictationSoundsBox });
        DictationSoundsVolumeBox.ValueChanged += (_, _) =>
        {
            // Pendant un glissement, le son attend que le curseur soit lâché.
            if (!DictationSoundsVolumeBox.IsMouseCaptureWithin)
                PreviewDictationSound();
        };
        DictationSoundsVolumeBox.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => PreviewDictationSound()));
        WakeWordBox = Check("Wake the dictation with a keyword", _settings.WakeWordEnabled);
        WakeWordTextBox = new TextBox { Text = _settings.WakeWord, MinWidth = 190, HorizontalAlignment = HorizontalAlignment.Left };
        WakeWordSensitivityBox = PercentSlider(_settings.WakeWordSensitivity);
        WakeWordSensitivityBox.ToolTip = Localizer.Instance["Left: fewer false wake-ups. Right: fewer missed keywords."];
        WakeWordError = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        WakeWordError.SetResourceReference(TextBlock.ForegroundProperty, "HaictorStateFailedBrush");
        WakeWordTextBox.LostFocus += (_, _) => CheckKeyword();
        VoiceSendBox = Check("Send by saying the keyword then \"Send\", at any time", _settings.VoiceSend);
        WakeWordBox.Checked += (_, _) => DownloadMissing();
        AddRow(grid, DictationSoundsBox);
        AddRow(grid, DictationSoundsVolumeBox, "Sounds volume");
        AddRow(grid, WakeWordBox);
        AddRow(grid, WakeWordTextBox, "Keyword");
        AddRow(grid, WakeWordError);
        AddRow(grid, WakeWordSensitivityBox, "Sensitivity");
        AddRow(grid, VoiceSendBox);
    }

    /// <summary>Lignes du tableau de bord : risque des autorisations, réponse suggérée.</summary>
    private void AddDashboardVoiceRows(Grid grid)
    {
        SummaryRiskBox = Check("Risk level of permissions", _settings.SummaryRisk);
        SummarySuggestionBox = Check("Suggested answer", _settings.SummarySuggestion);
        AddRow(grid, SummaryRiskBox);
        AddRow(grid, SummarySuggestionBox);
    }

    /// <summary>Rubrique "Annonce vocale" : mode, voix, volume, bouton "Écouter", téléchargement.</summary>
    private Grid AnnounceSection(SpeechDownload? download)
    {
        _download = download;
        var grid = new Grid { Margin = new Thickness(0, 24, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AnnounceBox = ChoiceBox(AnnounceChoices, _settings.Announce);
        AnnounceVoiceBox = ChoiceBox([.. SpeechFiles.Voices.Select(voice => new SessionChoice<string>(voice.Name, voice.Label))],
            SpeechFiles.VoiceFor(_settings.AnnounceVoice).Name);
        AnnounceVolumeBox = PercentSlider(_settings.AnnounceVolume);
        ListenButton = new Button { Content = Localizer.Instance["Listen"], HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 120 };
        SpeechProgress = new ProgressBar { Maximum = 1, Height = 4, Width = 190, HorizontalAlignment = HorizontalAlignment.Left };
        SpeechStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
        SpeechStatus.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        RetryButton = new Button { Content = Localizer.Instance["Retry"], HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 120, Visibility = Visibility.Collapsed };
        RetryButton.Click += (_, _) => DownloadMissing();
        if (download is not null)
        {
            SpeechProgress.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new Binding(nameof(SpeechDownload.Progress)) { Source = download, Mode = BindingMode.OneWay });
            SpeechProgress.SetBinding(UIElement.VisibilityProperty,
                new Binding(nameof(SpeechDownload.IsRunning)) { Source = download, Converter = new BooleanToVisibilityConverter() });
            SpeechStatus.SetBinding(TextBlock.TextProperty, new Binding(nameof(SpeechDownload.Status)) { Source = download, Mode = BindingMode.OneWay });
            RetryButton.SetBinding(UIElement.VisibilityProperty,
                new Binding(nameof(SpeechDownload.Failed)) { Source = download, Converter = new BooleanToVisibilityConverter() });
            ListenButton.Click += async (_, _) => await ListenAsync();
        }
        else
        {
            SpeechProgress.Visibility = Visibility.Collapsed;
            ListenButton.IsEnabled = false;
        }
        AnnounceBox.SelectionChanged += (_, _) => DownloadMissing();
        AnnounceVoiceBox.SelectionChanged += (_, _) => DownloadMissing();
        var note = new TextBlock
        {
            Text = Localizer.Instance["Read aloud on this computer by Piper. The voice is downloaded when the announcement is turned on."],
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 4),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        AddRow(grid, new TextBlock { Text = Localizer.Instance["Voice announcement"], FontWeight = FontWeights.SemiBold });
        AddRow(grid, note);
        AddRow(grid, AnnounceBox, "Announce");
        AddRow(grid, AnnounceVoiceBox, "Voice");
        AddRow(grid, AnnounceVolumeBox, "Volume");
        AddRow(grid, ListenButton);
        AddRow(grid, SpeechProgress);
        AddRow(grid, SpeechStatus);
        AddRow(grid, RetryButton);
        return grid;
    }

    /// <summary>Réglages de la voix tels qu'ils sont choisis dans la fenêtre, pas encore enregistrés.</summary>
    private AppSettings ChosenVoiceSettings() => new()
    {
        Announce = Selected<AnnounceMode>(AnnounceBox),
        AnnounceVoice = Selected<string>(AnnounceVoiceBox),
        WakeWordEnabled = WakeWordBox.IsChecked == true,
    };

    /// <summary>Télécharge aussitôt ce qui manque aux fonctions cochées (annonce, mot clé).</summary>
    private void DownloadMissing()
    {
        if (_download is { } download)
            _ = download.InstallAsync(download.Missing(ChosenVoiceSettings(), Localizer.Instance.IsFrench));
    }

    /// <summary>"Écouter" : phrase d'essai avec la voix et le volume choisis, voix téléchargée d'abord si besoin.</summary>
    private async Task ListenAsync()
    {
        if (_download is not { } download)
            return;
        var voice = SpeechFiles.VoiceFor(Selected<string>(AnnounceVoiceBox));
        ListenButton.IsEnabled = false;
        try
        {
            if (!await download.InstallAsync(download.Files.MissingPiper(voice)))
                return;
            _listen ??= new PiperSpeech(download.Files, () => SpeechFiles.VoiceFor(Selected<string>(AnnounceVoiceBox)),
                () => (int)AnnounceVolumeBox.Value, Panel.Dispatcher);
            var played = new TaskCompletionSource();
            _listen.Speak(Localizer.Instance[ListenSample], () => played.TrySetResult());
            await played.Task;
        }
        finally
        {
            ListenButton.IsEnabled = true;
        }
    }

    private void PreviewDictationSound()
    {
        if (!DictationSoundsVolumeBox.IsEnabled)
            return;
        _soundsPreview ??= new DictationSounds(() => true, () => 100);
        _soundsPreview.Preview(Core.Chat.DictationCue.Started, (int)DictationSoundsVolumeBox.Value);
    }

    private void ApplyVoice()
    {
        _settings.DictationSounds = DictationSoundsBox.IsChecked == true;
        _settings.DictationSoundsVolume = (int)DictationSoundsVolumeBox.Value;
        _settings.WakeWordEnabled = WakeWordBox.IsChecked == true;
        if (WakeWordTextBox.Text.Trim() is { Length: > 0 } keyword && WakeWords.Words(keyword).Count > 0
            && (keyword == _settings.WakeWord || UnknownKeywordWords(keyword).Count == 0))
            _settings.WakeWord = keyword;
        _settings.WakeWordSensitivity = (int)WakeWordSensitivityBox.Value;
        _settings.VoiceSend = VoiceSendBox.IsChecked == true;
        _settings.SummaryRisk = SummaryRiskBox.IsChecked == true;
        _settings.SummarySuggestion = SummarySuggestionBox.IsChecked == true;
        _settings.Announce = Selected<AnnounceMode>(AnnounceBox);
        _settings.AnnounceVoice = Selected<string>(AnnounceVoiceBox);
        _settings.AnnounceVolume = (int)AnnounceVolumeBox.Value;
    }

    /// <summary>Mot clé saisi contrôlé contre le vocabulaire du modèle de reconnaissance, s'il est téléchargé.</summary>
    private void CheckKeyword()
    {
        var unknown = UnknownKeywordWords(WakeWordTextBox.Text);
        WakeWordError.Text = unknown.Count == 0 ? "" : Localizer.Instance.Format("Words unknown to the recognition: {0}", string.Join(", ", unknown));
        WakeWordError.Visibility = unknown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private IReadOnlyList<string> UnknownKeywordWords(string keyword)
    {
        if (_download is null)
            return [];
        try
        {
            return Audio.VoskRecognizer.UnknownWords(_download.Files, Localizer.Instance.IsFrench, keyword);
        }
        catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Core.Diagnostics.Log.Error("Mot clé : contrôle du vocabulaire impossible", exception);
            return [];
        }
    }

    private static CheckBox Check(string label, bool isChecked) => new()
    {
        Content = Localizer.Instance[label],
        IsChecked = isChecked,
    };

    private static Slider PercentSlider(int value) => new()
    {
        Minimum = 0,
        Maximum = 100,
        Value = Math.Clamp(value, 0, 100),
        Width = 190,
        SmallChange = 5,
        LargeChange = 10,
        IsSnapToTickEnabled = true,
        TickFrequency = 5,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,
    };
}
