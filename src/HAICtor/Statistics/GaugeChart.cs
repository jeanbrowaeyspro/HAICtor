using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.Stats;

namespace HAICtor.Statistics;

/// <summary>Relevés d'un forfait et éventuelles estimations dans les intervalles sans relevé.</summary>
public sealed record GaugeSeries(string Name, Brush Brush, IReadOnlyList<GaugeReading> Readings,
    IReadOnlyList<IReadOnlyList<GaugeReading>> Estimate);

/// <summary>Jauges de même durée sur une échelle commune de 0 à 100 %, avec une courbe par forfait.</summary>
public sealed class GaugeChart : ChartBase
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series),
        typeof(IReadOnlyList<GaugeSeries>), typeof(GaugeChart),
        new FrameworkPropertyMetadata(Array.Empty<GaugeSeries>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FromProperty = DependencyProperty.Register(nameof(From), typeof(DateTimeOffset),
        typeof(GaugeChart), new FrameworkPropertyMetadata(default(DateTimeOffset), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ToProperty = DependencyProperty.Register(nameof(To), typeof(DateTimeOffset),
        typeof(GaugeChart), new FrameworkPropertyMetadata(default(DateTimeOffset), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowResetsProperty = DependencyProperty.Register(nameof(ShowResets), typeof(bool),
        typeof(GaugeChart), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double MarkerRadius = 4;

    /// <summary>Distance en pixels jusqu'à laquelle l'info-bulle donne le point estimé le plus proche.</summary>
    private const double EstimateHitDistance = 12;

    private double? _hoverX;

    public IReadOnlyList<GaugeSeries> Series
    {
        get => (IReadOnlyList<GaugeSeries>)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public DateTimeOffset From
    {
        get => (DateTimeOffset)GetValue(FromProperty);
        set => SetValue(FromProperty, value);
    }

    public DateTimeOffset To
    {
        get => (DateTimeOffset)GetValue(ToProperty);
        set => SetValue(ToProperty, value);
    }

    /// <summary>Trait vertical à chaque remise à zéro de la jauge.</summary>
    public bool ShowResets
    {
        get => (bool)GetValue(ShowResetsProperty);
        set => SetValue(ShowResetsProperty, value);
    }

    private TimeSpan Span => To - From;

    private bool InRange(GaugeReading reading) => reading.At >= From && reading.At <= To;

    private TimeSpan BreakAfter(GaugeReading reading) => GaugeEstimate.BreakAfter(reading, To);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var plot = Plot;
        if (Span <= TimeSpan.Zero || plot.Width <= 0 || plot.Height <= 0)
            return;
        DrawValueAxis(dc, 100, 4, value => value.ToString("0", CultureInfo.CurrentCulture) + " %");
        DrawTimeAxis(dc);
        if (ShowResets)
            foreach (var series in Series)
                DrawResets(dc, series);
        foreach (var series in Series)
        {
            DrawEstimate(dc, series);
            DrawReadings(dc, series);
        }

        if (_hoverX is { } hover)
        {
            var hoverPen = new Pen(Resource("HaictorMutedTextBrush"), 1);
            hoverPen.Freeze();
            dc.DrawLine(hoverPen, new Point(hover, plot.Top), new Point(hover, plot.Bottom));
        }
    }

    private void DrawReadings(DrawingContext dc, GaugeSeries series)
    {
        var pen = new Pen(series.Brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var geometry = new StreamGeometry();
        var isolated = new List<Point>();
        using (var context = geometry.Open())
        {
            GaugeReading? previous = null;
            var figure = new List<Point>();
            foreach (var reading in series.Readings.Where(InRange))
            {
                var point = new Point(X(reading.At), Y(reading.Percent));
                if (previous is null || reading.At - previous.At > BreakAfter(previous))
                {
                    EndFigure();
                    context.BeginFigure(point, false, false);
                }
                else
                    context.LineTo(point, true, true);
                figure.Add(point);
                previous = reading;
            }
            EndFigure();

            // Relevé sans voisin assez proche : un point, faute de segment.
            void EndFigure()
            {
                if (figure.Count == 1)
                    isolated.Add(figure[0]);
                figure.Clear();
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
        foreach (var point in isolated)
            dc.DrawEllipse(series.Brush, null, point, MarkerRadius, MarkerRadius);
    }

    /// <summary>Segments estimés en pointillé, de la couleur de la courbe.</summary>
    private void DrawEstimate(DrawingContext dc, GaugeSeries series)
    {
        if (series.Estimate.Count == 0)
            return;
        var pen = new Pen(series.Brush, 1.5) { DashStyle = new DashStyle([3, 2], 0), LineJoin = PenLineJoin.Round };
        pen.Freeze();
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var segment in series.Estimate)
            {
                var visible = segment.Where(InRange).ToList();
                if (visible.Count < 2)
                    continue;
                context.BeginFigure(new Point(X(visible[0].At), Y(visible[0].Percent)), false, false);
                context.PolyLineTo([.. visible.Skip(1).Select(r => new Point(X(r.At), Y(r.Percent)))], true, true);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>
    /// Libellés du temps selon la durée : toutes les 3 h sur un jour, chaque jour sur une semaine, chaque lundi sur
    /// quelques semaines, chaque mois au-delà. Un libellé qui chevaucherait le précédent est sauté.
    /// </summary>
    private void DrawTimeAxis(DrawingContext dc)
    {
        var plot = Plot;
        var (from, to) = (From.LocalDateTime, To.LocalDateTime);
        var right = double.NegativeInfinity;
        foreach (var (at, label) in Ticks(from, to))
        {
            var x = X(new DateTimeOffset(at));
            var text = Text(label, muted: true);
            var left = x - text.Width / 2;
            if (left < right + 6 || left + text.Width > ActualWidth)
                continue;
            dc.DrawText(text, new Point(left, plot.Bottom + 4));
            right = left + text.Width;
        }
    }

    private IEnumerable<(DateTime At, string Label)> Ticks(DateTime from, DateTime to)
    {
        var culture = CultureInfo.CurrentCulture;
        if (Span <= TimeSpan.FromDays(1.5))
        {
            for (var at = from.Date.AddHours(from.Hour / 3 * 3 + 3); at <= to; at = at.AddHours(3))
                yield return (at, at.Hour == 0 ? at.ToString("ddd dd", culture) : at.ToString("HH:mm", culture));
        }
        else if (Span <= TimeSpan.FromDays(8))
        {
            for (var at = from.Date.AddDays(1); at <= to; at = at.AddDays(1))
                yield return (at, at.ToString("ddd dd", culture));
        }
        else if (Span <= TimeSpan.FromDays(120))
        {
            for (var at = StatisticsReport.BucketOf(StatsPeriod.Week, from).AddDays(7); at <= to; at = at.AddDays(7))
                yield return (at, at.ToString("dd/MM", culture));
        }
        else
        {
            for (var at = StatisticsReport.BucketOf(StatsPeriod.Month, from).AddMonths(1); at <= to; at = at.AddMonths(1))
                yield return (at, at.ToString("MMM", culture));
        }
    }

    /// <summary>Trait pointillé à chaque remise à zéro connue, à la minute près (l'heure annoncée varie de quelques ms).</summary>
    private void DrawResets(DrawingContext dc, GaugeSeries series)
    {
        var plot = Plot;
        var pen = new Pen(series.Brush, 1) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        var resets = series.Readings.Select(r => r.ResetsAt).OfType<DateTimeOffset>()
            .Select(at => new DateTimeOffset(at.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, at.Offset))
            .Where(at => at > From && at <= To).Distinct();
        foreach (var reset in resets)
        {
            var x = Math.Round(X(reset)) + 0.5;
            dc.DrawLine(pen, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
    }

    private double X(DateTimeOffset at) => Plot.Left + Plot.Width * (at - From).TotalMilliseconds / Span.TotalMilliseconds;

    private double Y(double percent) => Plot.Bottom - Plot.Height * Math.Clamp(percent, 0, 100) / 100;

    protected override string? HitText(Point point)
    {
        var plot = Plot;
        if (Span <= TimeSpan.Zero || plot.Width <= 0 || !plot.Contains(point))
            return null;
        var at = From + TimeSpan.FromMilliseconds(Span.TotalMilliseconds * (point.X - plot.Left) / plot.Width);
        return DescribeAt(at);
    }

    internal string? DescribeAt(DateTimeOffset at)
    {
        var lines = Series.Select(series => Describe(series, at)).OfType<string>();
        var text = string.Join(Environment.NewLine, lines);
        return text.Length == 0 ? null : text;
    }

    private string? Describe(GaugeSeries series, DateTimeOffset at)
    {
        var nearest = series.Readings.Where(InRange).MinBy(r => Math.Abs((r.At - at).Ticks));
        if (nearest is not null && ((nearest.At - at).Duration() <= BreakAfter(nearest) || Math.Abs(X(nearest.At) - X(at)) <= MarkerRadius))
            return Line(nearest, TokenFormat.Percent(nearest.Percent));
        var estimated = series.Estimate.SelectMany(segment => segment).Where(InRange).MinBy(r => Math.Abs((r.At - at).Ticks));
        if (estimated is null || Math.Abs(X(estimated.At) - X(at)) > EstimateHitDistance)
            return null;
        return Line(estimated, Localizer.Instance.Format("{0} (estimated)", TokenFormat.Percent(estimated.Percent)));

        string Line(GaugeReading reading, string percent)
        {
            var format = Span <= TimeSpan.FromDays(8) ? "ddd dd HH:mm" : "ddd dd/MM HH:mm";
            return $"{series.Name}  {percent}  ·  {reading.At.LocalDateTime.ToString(format, CultureInfo.CurrentCulture)}";
        }
    }

    protected override void OnHover(Point? point)
    {
        _hoverX = point is { } p && Plot.Contains(p) ? p.X : null;
        InvalidateVisual();
    }
}
