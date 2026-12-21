using System.Windows;
using System.Windows.Media;
using HAICtor.Core.Settings;
using Microsoft.Win32;

namespace HAICtor.Theming;

/// <summary>
/// Applique le thème Fluent (Système, Clair, Sombre) et renseigne les brosses propres à HAICtor
/// (couleur de chaque type d'élément, état des sessions, texte atténué). Aucune couleur n'est écrite dans un XAML.
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly Application _application;

    public ThemeManager(Application application)
    {
        _application = application;
        AddCommonResources(application.Resources);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Styles, convertisseurs et polices communs à toute l'interface (une seule fois par application).</summary>
    private static void AddCommonResources(ResourceDictionary resources)
    {
        var source = new Uri("/HAICtor;component/Theming/CommonResources.xaml", UriKind.Relative);
        if (!resources.MergedDictionaries.Any(d => d.Source == source))
            resources.MergedDictionaries.Add(new ResourceDictionary { Source = source });
    }

    public ThemeChoice Choice { get; private set; } = ThemeChoice.System;

    public bool IsDark { get; private set; }

    /// <summary>Thème appliqué (choix de l'utilisateur ou changement du thème de Windows).</summary>
    public event EventHandler? Changed;

    public void Apply(ThemeChoice choice)
    {
        Choice = choice;
        IsDark = choice switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => SystemUsesDarkTheme(),
        };
        _application.ThemeMode = choice switch
        {
            ThemeChoice.Dark => ThemeMode.Dark,
            ThemeChoice.Light => ThemeMode.Light,
            _ => ThemeMode.System,
        };
        ApplyBrushes(_application.Resources, IsDark);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static bool SystemUsesDarkTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    /// <summary>Brosses de l'application, une palette par thème.</summary>
    internal static void ApplyBrushes(ResourceDictionary resources, bool dark)
    {
        Set(resources, "HaictorGroupBrush", dark ? "#E8B04A" : "#B07A12");
        Set(resources, "HaictorProjectBrush", dark ? "#5AA9F0" : "#1A6FC4");
        Set(resources, "HaictorEnvironmentBrush", dark ? "#5CC98A" : "#1E8A4C");
        Set(resources, "HaictorSessionBrush", dark ? "#B79BF0" : "#6E48C0");
        Set(resources, "HaictorStateRunningBrush", dark ? "#4CC2FF" : "#0F6CBD");
        // Pastille de la barre latérale : l'agent travaille (vert), réponse finie pas encore vue (bleu).
        Set(resources, "HaictorStateWorkingBrush", dark ? "#6CCB5F" : "#0F7B0F");
        Set(resources, "HaictorStateFinishedBrush", dark ? "#4CC2FF" : "#0F6CBD");
        Set(resources, "HaictorStateWaitingBrush", dark ? "#F2A33A" : "#C46A00");
        Set(resources, "HaictorStateWaitingRowBrush", dark ? "#4DF2A33A" : "#40F28C1A");
        // Ligne d'une session de la sélection multiple (Ctrl+clic, Maj+clic).
        Set(resources, "HaictorMarkedRowBrush", dark ? "#594CC2FF" : "#400F6CBD");
        Set(resources, "HaictorStateEndedBrush", dark ? "#8A8F98" : "#8A8F98");
        Set(resources, "HaictorStateFailedBrush", dark ? "#F27C7C" : "#C42B1C");
        Set(resources, "HaictorUsageWarningBrush", dark ? "#E8C547" : "#B58B00");
        Set(resources, "HaictorMutedTextBrush", dark ? "#A0A6B0" : "#5F6670");
        Set(resources, "HaictorPanelBrush", dark ? "#1A1A1A" : "#F3F3F3");
        Set(resources, "HaictorBorderBrush", dark ? "#2D2D2D" : "#E0E0E0");
        Set(resources, "HaictorDiffAddedBrush", dark ? "#1E3A28" : "#DCF5E3");
        Set(resources, "HaictorDiffRemovedBrush", dark ? "#46242A" : "#FBE1E1");
        Set(resources, "HaictorDiffAddedTextBrush", dark ? "#5CC98A" : "#1E8A4C");
        Set(resources, "HaictorDiffRemovedTextBrush", dark ? "#F0787C" : "#C42B1C");
        Set(resources, "HaictorDiffHunkBrush", dark ? "#1F2A38" : "#E6EEF8");
        Set(resources, "HaictorChatUserBubbleBrush", dark ? "#26374A" : "#DCEBFA");
        Set(resources, "HaictorChatToolBrush", dark ? "#202020" : "#F7F7F7");
        Set(resources, "HaictorCodeBackgroundBrush", dark ? "#161616" : "#F0F0F0");
        Set(resources, "HaictorCodeTextBrush", dark ? "#E6C07B" : "#A3156B");
        // Coloration syntaxique des blocs de code (CodeHighlighter), d'après les thèmes Dark+ et Light+ de VS Code.
        Set(resources, "HaictorCodeKeywordBrush", dark ? "#569CD6" : "#0000FF");
        Set(resources, "HaictorCodeTypeBrush", dark ? "#4EC9B0" : "#267F99");
        Set(resources, "HaictorCodeStringBrush", dark ? "#CE9178" : "#A31515");
        Set(resources, "HaictorCodeCommentBrush", dark ? "#6A9955" : "#008000");
        Set(resources, "HaictorCodeNumberBrush", dark ? "#B5CEA8" : "#098658");
        Set(resources, "HaictorCodeFunctionBrush", dark ? "#DCDCAA" : "#795E26");
        Set(resources, "HaictorCodeVariableBrush", dark ? "#9CDCFE" : "#001080");
        Set(resources, "HaictorCodeAttributeBrush", dark ? "#9CDCFE" : "#E50000");
        Set(resources, "HaictorCodeTagBrush", dark ? "#569CD6" : "#800000");
        Set(resources, "HaictorLinkBrush",dark ? "#5AA9F0" : "#0F6CBD");
        Set(resources, "HaictorPermissionBrush", dark ? "#3A2E1A" : "#FFF4E0");
        Set(resources, "HaictorPermissionBorderBrush", dark ? "#F2A33A" : "#C46A00");
        // Séries des graphiques des statistiques (une couleur par modèle, StatsDatabase.ModelColorCount), dans un ordre
        // fixe validé pour les daltoniens.
        string[] series = dark
            ? ["#3987E5", "#D95926", "#199E70", "#C98500", "#D55181", "#9B6BE0", "#C9A8F5", "#26B3C2", "#B08560", "#0CA30C"]
            : ["#2A78D6", "#EB6834", "#1BAF7A", "#EDA100", "#E87BA4", "#7A45C9", "#AE86E8", "#0E8FA0", "#8A6244", "#008300"];
        for (var i = 0; i < series.Length; i++)
            Set(resources, $"HaictorSeries{i + 1}Brush", series[i]);
        Set(resources, "HaictorChartGridBrush", dark ? "#383835" : "#E6E6E3");
        // Zone de saisie du chat : couleurs (et non brosses) pour en refaire localement les brosses du TextBox Fluent.
        resources["HaictorInputColor"] = ColorOf(dark ? "#2E2E2E" : "#FFFFFF");
        resources["HaictorInputBorderColor"] = ColorOf(dark ? "#6A6A6A" : "#8A8A8A");
    }

    private static void Set(ResourceDictionary resources, string key, string color)
    {
        var brush = new SolidColorBrush(ColorOf(color));
        brush.Freeze();
        resources[key] = brush;
    }

    private static Color ColorOf(string color) => (Color)ColorConverter.ConvertFromString(color);

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (Choice == ThemeChoice.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
            _application.Dispatcher.BeginInvoke(() => Apply(ThemeChoice.System));
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
}
