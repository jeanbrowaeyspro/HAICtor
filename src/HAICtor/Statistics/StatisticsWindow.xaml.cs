using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Stats;
using HAICtor.Core.ViewModels;
using HAICtor.Theming;

namespace HAICtor.Statistics;

/// <summary>Élément de légende : nom du modèle et sa couleur.</summary>
public sealed record LegendItem(string Name, Brush Brush);

/// <summary>
/// Fenêtre Statistiques, ouverte par un clic sur les jauges ou depuis le menu : relue à chaque indexation, à chaque
/// changement de période, de langue ou de thème. Double-clic sur une session connue de HAICtor : elle s'ouvre.
/// </summary>
public partial class StatisticsWindow : Window
{
    private readonly StatisticsService _statistics;
    private readonly ThemeManager _theme;
    private readonly Action<Guid> _openSession;

    /// <summary>Durée de la courbe 5 h choisie, en jours.</summary>
    private int _fiveHourDays = 7;

    public StatisticsWindow(StatisticsService statistics, Func<StatsPlaces> places, Action<Guid> openSession,
        ThemeManager theme)
    {
        InitializeComponent();
        _statistics = statistics;
        _theme = theme;
        _openSession = openSession;
        Model = new StatisticsViewModel(statistics.Database, places);
        DataContext = Model;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatisticsViewModel.Report))
                ShowReport();
            else if (e.PropertyName == nameof(StatisticsViewModel.Period))
                CheckPeriod();
        };
        statistics.Updated += OnStatisticsUpdated;
        statistics.Gauges.Recorded += OnStatisticsUpdated;
        theme.Changed += OnThemeChanged;
        Localizer.Instance.PropertyChanged += OnFormatChanged;
        PreviewMouseWheel += OnPreviewMouseWheel;
        CheckPeriod();
        Model.RefreshAsync().Forget();
    }

    public StatisticsViewModel Model { get; }

    protected override void OnClosed(EventArgs e)
    {
        _statistics.Updated -= OnStatisticsUpdated;
        _statistics.Gauges.Recorded -= OnStatisticsUpdated;
        _theme.Changed -= OnThemeChanged;
        Localizer.Instance.PropertyChanged -= OnFormatChanged;
        base.OnClosed(e);
    }

    private void ShowReport()
    {
        var report = Model.Report;
        Legend.ItemsSource = report?.Models.Select(model => new LegendItem(model.Name, SeriesBrush(model.Color))).ToList();
        EmptyHint.Visibility = Model.HasData ? Visibility.Collapsed : Visibility.Visible;
        ShowGauges();
    }

    private Brush SeriesBrush(int index) => TryFindResource(ChartBase.SeriesBrushKey(index)) as Brush ?? Brushes.Gray;

    /// <summary>Une même couleur par forfait sur les deux graphiques. Seul Claude dispose d'estimations.</summary>
    private void ShowGauges()
    {
        if (Model.Report is not { } report)
            return;
        Show(FiveHourChart, FiveHourNote, report.Now.AddDays(-_fiveHourDays), report.FiveHour, report.FiveHourEstimate, report.CodexFiveHour);
        Show(WeekChart, WeekNote, report.WeekFrom, report.Week, report.WeekEstimate, report.CodexWeek);

        void Show(GaugeChart chart, TextBlock note, DateTimeOffset from, IReadOnlyList<GaugeReading> claude,
            IReadOnlyList<IReadOnlyList<GaugeReading>> estimate, IReadOnlyList<GaugeReading> codex)
        {
            (chart.From, chart.To) = (from, report.Now);
            var series = new List<GaugeSeries>();
            var estimated = estimate.Any(segment => segment.Count > 1 && segment[^2].At >= from);
            if (estimated || claude.Count > 0 && claude[^1].At >= from)
                series.Add(new GaugeSeries("Claude", SeriesBrush(0), claude, estimate));
            if (codex.Count > 0 && codex[^1].At >= from)
                series.Add(new GaugeSeries("ChatGPT", SeriesBrush(1), codex, []));
            chart.Series = series;
            note.Visibility = estimated ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnFiveHourSpanChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && int.TryParse(tag, out var days))
        {
            _fiveHourDays = days;
            if (IsInitialized)
                ShowGauges();
        }
    }

    private void CheckPeriod()
    {
        foreach (var button in new[] { DayButton, WeekButton, MonthButton })
            button.IsChecked = Equals(button.Tag, Model.Period);
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: StatsPeriod period })
            Model.Period = period;
    }

    private void OnSessionDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SessionList.SelectedItem is StatsSessionLine { HaictorId: { } id })
            _openSession(id);
    }

    private void OnStatisticsUpdated(object? sender, EventArgs e) => Model.RefreshAsync().Forget();

    /// <summary>Les graphiques relisent leurs couleurs à chaque dessin : un thème changé demande de les redessiner.</summary>
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        foreach (var chart in new ChartBase[] { BarChart, FiveHourChart, WeekChart })
            chart.InvalidateVisual();
        ShowReport();
    }

    /// <summary>Langue changée : textes refaits sans relire la base.</summary>
    private void OnFormatChanged(object? sender, EventArgs e)
    {
        Model.Refresh();
        ShowReport();
    }

    /// <summary>Les listes ne défilent pas d'elles-mêmes : la molette fait défiler toute la fenêtre.</summary>
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindScrollViewer(source) is { } list && list != Scroller)
        {
            e.Handled = true;
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta);
        }

        static ScrollViewer? FindScrollViewer(DependencyObject element)
        {
            for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current))
                if (current is ScrollViewer viewer)
                    return viewer;
            return null;
        }
    }
}

/// <summary>Décalage d'une ligne de l'arborescence : marge gauche.</summary>
public sealed class IndentConverter : IValueConverter
{
    public static readonly IndentConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness(value is double indent ? indent : 0, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
