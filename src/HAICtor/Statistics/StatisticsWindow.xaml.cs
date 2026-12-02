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

/// <summary>Élément de légende : nom de la famille de modèles et sa couleur.</summary>
public sealed record LegendItem(string Name, Brush Brush);

/// <summary>
/// Fenêtre Statistiques, ouverte par un clic sur les jauges ou depuis le menu : relue à chaque indexation, à chaque
/// changement de période, de langue ou de thème. Double-clic sur une session connue de HAICtor : elle s'ouvre.
/// </summary>
public partial class StatisticsWindow : Window
{
    private readonly StatisticsService _statistics;
    private readonly ThemeManager _theme;
    private readonly Func<double> _eurosPerDollar;
    private readonly Action<Guid> _openSession;

    /// <summary>Durée de la courbe 5 h choisie, en jours.</summary>
    private int _fiveHourDays = 7;

    public StatisticsWindow(StatisticsService statistics, Func<StatsPlaces> places, Func<double> eurosPerDollar, Action<Guid> openSession,
        ThemeManager theme)
    {
        InitializeComponent();
        _statistics = statistics;
        _theme = theme;
        _eurosPerDollar = eurosPerDollar;
        _openSession = openSession;
        Model = new StatisticsViewModel(statistics.Database, places, eurosPerDollar);
        DataContext = Model;
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatisticsViewModel.Report))
                ShowReport();
            else if (e.PropertyName == nameof(StatisticsViewModel.Period))
                CheckPeriod();
        };
        statistics.Updated += OnStatisticsUpdated;
        statistics.RateChanged += OnFormatChanged;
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
        _statistics.RateChanged -= OnFormatChanged;
        _theme.Changed -= OnThemeChanged;
        Localizer.Instance.PropertyChanged -= OnFormatChanged;
        base.OnClosed(e);
    }

    private void ShowReport()
    {
        var report = Model.Report;
        BarChart.EurosPerDollar = _eurosPerDollar();
        Legend.ItemsSource = report?.Families.Select(f => new LegendItem(ModelFamily.Name(f),
            TryFindResource(ChartBase.SeriesBrushKey(f)) as Brush ?? Brushes.Gray)).ToList();
        EmptyHint.Visibility = Model.HasData ? Visibility.Collapsed : Visibility.Visible;
        ShowGauges();
    }

    /// <summary>Courbe 5 h sur la durée choisie, courbe semaine sur la période choisie.</summary>
    private void ShowGauges()
    {
        var report = Model.Report;
        FiveHourChart.Readings = report?.FiveHour;
        WeekChart.Readings = report?.Week;
        FiveHourChart.Estimate = report?.FiveHourEstimate;
        WeekChart.Estimate = report?.WeekEstimate;
        FiveHourNote.Visibility = report?.FiveHourEstimate.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WeekNote.Visibility = report?.WeekEstimate.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (report is not null)
        {
            (FiveHourChart.From, FiveHourChart.To) = (report.Now.AddDays(-_fiveHourDays), report.Now);
            (WeekChart.From, WeekChart.To) = (report.WeekFrom, report.Now);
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

    /// <summary>Langue ou taux changé : textes et coûts refaits sans relire la base.</summary>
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
