using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Ligne du tableau : un groupe (HAICtor et ses sessions, Claude hors de HAICtor) ou une ligne de son détail.
/// La barre est proportionnelle au plus gros groupe.
/// </summary>
public sealed class RamLine(string name, int processes, long bytes, Brush brush, double fraction, bool isStrong,
    IReadOnlyList<RamLine>? children = null, bool isExpanded = false, Action<bool>? expandedChanged = null)
{
    public string Name { get; } = name;
    public int Processes { get; } = processes;
    public string Memory { get; } = UsageBarViewModel.MemoryText(bytes);
    public Brush Brush { get; } = brush;
    public bool IsStrong { get; } = isStrong;
    public IReadOnlyList<RamLine> Children { get; } = children ?? [];
    public bool IsGroup => children is not null;

    /// <summary>Détail décalé sous le nom de son groupe.</summary>
    public Thickness Indent => IsGroup ? default : new Thickness(20, 0, 0, 0);

    public GridLength BarFill { get; } = new(Math.Clamp(fraction, 0, 1), GridUnitType.Star);
    public GridLength BarRest { get; } = new(1 - Math.Clamp(fraction, 0, 1), GridUnitType.Star);

    /// <summary>Détail déplié, gardé d'un relevé à l'autre par la fenêtre.</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            isExpanded = value;
            expandedChanged?.Invoke(value);
        }
    }
}

/// <summary>Entrée de la légende de la barre du PC : pastille, nom, mémoire et part.</summary>
public sealed record RamLegendItem(string Name, string Value, Brush Brush);

/// <summary>
/// Détail de la mémoire vive : RAM du PC et part de chaque famille, évolution sur 10 minutes, puis HAICtor et ses
/// sessions et les processus de Claude hors de HAICtor, chacun dépliable. Suit les relevés du moniteur (toutes les 3 s).
/// </summary>
public partial class RamWindow : Window
{
    private const string HaictorGroup = "haictor";

    private readonly RamHistory _history;
    private readonly HashSet<string> _expanded = [];

    public RamWindow(RamHistory history)
    {
        InitializeComponent();
        _history = history;
        _history.Added += OnAdded;
        Localizer.Instance.PropertyChanged += OnLanguageChanged;
        Refresh();
    }

    protected override void OnClosed(EventArgs e)
    {
        _history.Added -= OnAdded;
        Localizer.Instance.PropertyChanged -= OnLanguageChanged;
        base.OnClosed(e);
    }

    private void OnAdded(object? sender, EventArgs e) => Refresh();

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();

    private void OnZoomChanged(object sender, RoutedEventArgs e) => Chart.Zoom = ZoomBox.IsChecked == true;

    /// <summary>"PC : 18,2 Go utilisés sur 32,0 Go (57 %)".</summary>
    public static string PcText(RamReport report) => Localizer.Instance.Format("PC: {0} used of {1} ({2}%)",
        UsageBarViewModel.MemoryText(report.PcUsedBytes), UsageBarViewModel.MemoryText(report.PcTotalBytes),
        Percent(report.PcUsedBytes, report.PcTotalBytes));

    private static string Percent(long part, long total) =>
        (total > 0 ? 100d * part / total : 0).ToString("0", CultureInfo.CurrentCulture);

    private Brush BrushOf(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    private void Refresh()
    {
        if (_history.Latest is not { } report)
            return;
        var localizer = Localizer.Instance;
        var known = report.PcTotalBytes > 0;
        PcLine.Text = known ? PcText(report) : localizer.Format("RAM total {0}", UsageBarViewModel.MemoryText(report.TotalBytes));

        // Familles de bas en haut du graphique, dans le même ordre et les mêmes couleurs que la barre et la légende.
        List<(string Name, string Key, long Bytes)> families =
        [
            (localizer["HAICtor and its sessions"], RamChart.SeriesKeys[0], report.HaictorGroupBytes),
            .. RamReport.OutsideFamilies.Select((family, i) => (localizer[family.Label], RamChart.OutsideKey(i), report.BytesOf(family.Kind))),
        ];
        if (known)
        {
            families.Add((localizer["Other programs"], RamChart.SeriesKeys[^1], report.OthersBytes));
            families.Add((localizer["Free"], "HaictorChartGridBrush", report.PcFreeBytes));
        }
        ShareBar.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        ShareBar.Show(families.Select(family => (family.Key, family.Bytes)).ToList());
        Legend.ItemsSource = families
            .Select(family => new RamLegendItem(family.Name,
                known ? localizer.Format("{0} ({1}%)", UsageBarViewModel.MemoryText(family.Bytes), Percent(family.Bytes, report.PcTotalBytes))
                      : UsageBarViewModel.MemoryText(family.Bytes),
                BrushOf(family.Key)))
            .ToList();
        Chart.Show(_history.Reports);
        Groups.ItemsSource = GroupLines(report);
    }

    /// <summary>
    /// Groupes du tableau : HAICtor et ses sessions (application puis sessions), puis chaque famille hors de HAICtor
    /// (Claude, Vibe, Codex) s'il y en a.
    /// </summary>
    private List<RamLine> GroupLines(RamReport report)
    {
        var localizer = Localizer.Instance;
        var scale = (double)Math.Max(1, RamReport.OutsideFamilies.Select(family => report.BytesOf(family.Kind)).Append(report.HaictorGroupBytes).Max());
        List<RamLine> groups = [];

        void AddGroup(string key, string name, string brushKey, IReadOnlyList<RamRow> rows)
        {
            if (rows.Count == 0)
                return;
            var brush = BrushOf(brushKey);
            var children = rows
                .Select(row => new RamLine(row.Kind == RamKind.Haictor ? localizer["HAICtor application"] : row.Name,
                    row.Processes, row.Bytes, brush, row.Bytes / scale, row.IsShown))
                .ToList();
            var bytes = rows.Sum(row => row.Bytes);
            groups.Add(new RamLine(name, rows.Sum(row => row.Processes), bytes, brush, bytes / scale, true, children,
                _expanded.Contains(key), expanded => { if (expanded) _expanded.Add(key); else _expanded.Remove(key); }));
        }

        AddGroup(HaictorGroup, localizer["HAICtor and its sessions"], RamChart.SeriesKeys[0], report.HaictorRows.ToList());
        for (var i = 0; i < RamReport.OutsideFamilies.Length; i++)
        {
            var (kind, label) = RamReport.OutsideFamilies[i];
            AddGroup(kind.ToString(), localizer[label], RamChart.OutsideKey(i), report.RowsOf(kind).ToList());
        }
        return groups;
    }
}
