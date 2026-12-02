using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.Stats;

namespace HAICtor.Statistics;

/// <summary>
/// Courbe d'une jauge (5 h ou semaine) de <see cref="From"/> à <see cref="To"/>, de 0 à 100 %. La courbe des relevés
/// s'interrompt quand HAICtor n'a pas relevé la jauge (<see cref="GaugeEstimate.BreakAfter"/>) : l'estimation d'après la
/// consommation des sessions prend le relais en pointillé. Repères des remises à zéro en option, repère vertical et
/// info-bulle sous la souris.
/// </summary>
public sealed class GaugeChart : ChartBase
{
    public static readonly DependencyProperty ReadingsProperty = DependencyProperty.Register(nameof(Readings),
        typeof(IReadOnlyList<GaugeReading>), typeof(GaugeChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EstimateProperty = DependencyProperty.Register(nameof(Estimate),
        typeof(IReadOnlyList<IReadOnlyList<GaugeReading>>), typeof(GaugeChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FromProperty = DependencyProperty.Register(nameof(From), typeof(DateTimeOffset),
        typeof(GaugeChart), new FrameworkPropertyMetadata(default(DateTimeOffset), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ToProperty = DependencyProperty.Register(nameof(To), typeof(DateTimeOffset),
        typeof(GaugeChart), new FrameworkPropertyMetadata(default(DateTimeOffset), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SeriesIndexProperty = DependencyProperty.Register(nameof(SeriesIndex), typeof(int),
        typeof(GaugeChart), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowResetsProperty = DependencyProperty.Register(nameof(ShowResets), typeof(bool),
        typeof(GaugeChart), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double MarkerRadius = 4;

    /// <summary>Distance en pixels jusqu'à laquelle l'info-bulle donne le point estimé le plus proche.</summary>
    private const double EstimateHitDistance = 12;

    private double? _hoverX;

    public IReadOnlyList<GaugeReading>? Readings
    {
        get => (IReadOnlyList<GaugeReading>?)GetValue(ReadingsProperty);
        set => SetValue(ReadingsProperty, value);
    }

    /// <summary>Segments estimés là où la jauge n'a pas été relevée, tracés en pointillé.</summary>
    public IReadOnlyList<IReadOnlyList<GaugeReading>>? Estimate
    {
        get => (IReadOnlyList<IReadOnlyList<GaugeReading>>?)GetValue(EstimateProperty);
        set => SetValue(EstimateProperty, value);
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

    /// <summary>Couleur de la courbe : rang dans les séries du thème.</summary>
    public int SeriesIndex
    {
        get => (int)GetValue(SeriesIndexProperty);
        set => SetValue(SeriesIndexProperty, value);
    }

    /// <summary>Trait vertical à chaque remise à zéro de la jauge.</summary>
    public bool ShowResets
    {
        get => (bool)GetValue(ShowResetsProperty);
        set => SetValue(ShowResetsProperty, value);
    }

    private TimeSpan Span => To - From;

    private IEnumerable<GaugeReading> Visible => (Readings ?? []).Where(r => r.At >= From && r.At <= To);

    private TimeSpan BreakAfter(GaugeReading reading) => GaugeEstimate.BreakAfter(reading, To);

    private IEnumerable<GaugeReading> VisibleEstimate => (Estimate ?? []).SelectMany(segment => segment).Where(r => r.At >= From && r.At <= To);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var plot = Plot;
        if (Readings is null || Span <= TimeSpan.Zero || plot.Width <= 0 || plot.Height <= 0)
            return;
        DrawValueAxis(dc, 100, 4, value => value.ToString("0", CultureInfo.CurrentCulture) + " %");
        DrawTimeAxis(dc);
        if (ShowResets)
            DrawResets(dc);

        var brush = SeriesBrush(SeriesIndex);
        DrawEstimate(dc, brush);
        var pen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var geometry = new StreamGeometry();
        var isolated = new List<Point>();
        using (var context = geometry.Open())
        {
            GaugeReading? previous = null;
            var figure = new List<Point>();
            foreach (var reading in Visible)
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
            dc.DrawEllipse(brush, null, point, MarkerRadius, MarkerRadius);

        if (_hoverX is { } hover)
        {
            var hoverPen = new Pen(Resource("HaictorMutedTextBrush"), 1);
            hoverPen.Freeze();
            dc.DrawLine(hoverPen, new Point(hover, plot.Top), new Point(hover, plot.Bottom));
        }
    }

    /// <summary>Segments estimés en pointillé, de la couleur de la courbe.</summary>
    private void DrawEstimate(DrawingContext dc, Brush brush)
    {
        if (Estimate is not { Count: > 0 } estimate)
            return;
        var pen = new Pen(brush, 1.5) { DashStyle = new DashStyle([3, 2], 0), LineJoin = PenLineJoin.Round };
        pen.Freeze();
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var segment in estimate)
            {
                var visible = segment.Where(r => r.At >= From && r.At <= To).ToList();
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
    private void DrawResets(DrawingContext dc)
    {
        var plot = Plot;
        var pen = new Pen(Resource("HaictorMutedTextBrush"), 1) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        var resets = (Readings ?? []).Select(r => r.ResetsAt).OfType<DateTimeOffset>()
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
        if (Readings is null || Span <= TimeSpan.Zero || !plot.Contains(point))
            return null;
        var at = From + TimeSpan.FromMilliseconds(Span.TotalMilliseconds * (point.X - plot.Left) / plot.Width);
        var nearest = Visible.MinBy(r => Math.Abs((r.At - at).Ticks));
        if (nearest is not null && (nearest.At - at).Duration() <= BreakAfter(nearest))
            return Describe(nearest, TokenFormat.Percent(nearest.Percent));
        var estimated = VisibleEstimate.MinBy(r => Math.Abs((r.At - at).Ticks));
        if (estimated is null || Math.Abs(X(estimated.At) - point.X) > EstimateHitDistance)
            return null;
        return Describe(estimated, Localizer.Instance.Format("{0} (estimated)", TokenFormat.Percent(estimated.Percent)));
    }

    private string Describe(GaugeReading reading, string percent)
    {
        var format = Span <= TimeSpan.FromDays(8) ? "ddd dd HH:mm" : "ddd dd/MM HH:mm";
        return reading.At.LocalDateTime.ToString(format, CultureInfo.CurrentCulture) + Environment.NewLine + percent;
    }

    protected override void OnHover(Point? point)
    {
        _hoverX = point is { } p && Plot.Contains(p) ? p.X : null;
        InvalidateVisual();
    }
}
