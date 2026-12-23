using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;
using HAICtor.Statistics;

namespace HAICtor.Sessions;

/// <summary>
/// Mémoire des 10 dernières minutes en aires empilées : HAICtor et ses sessions en bas, agents hors de HAICtor,
/// puis les autres programmes. Échelle : toute la RAM du PC, ou sans les autres programmes (<see cref="Zoom"/>). Info-bulle et
/// repère vertical au relevé le plus proche de la souris.
/// </summary>
public sealed class RamChart : ChartBase
{
    private IReadOnlyList<RamReport> _reports = [];
    private bool _zoom;
    private RamReport? _hovered;

    /// <summary>Échelle limitée aux agents (HAICtor et les siens, ceux lancés ailleurs), sans les autres programmes.</summary>
    public bool Zoom
    {
        get => _zoom;
        set
        {
            _zoom = value;
            InvalidateVisual();
        }
    }

    /// <summary>Relevés du plus ancien au plus récent.</summary>
    public void Show(IReadOnlyList<RamReport> reports)
    {
        _reports = reports.ToList();
        InvalidateVisual();
    }

    /// <summary>
    /// Clés des brosses des séries, de bas en haut, dans les ressources du thème : HAICtor et ses sessions, chaque famille
    /// hors de HAICtor (<see cref="RamReport.OutsideFamilies"/>), autres programmes.
    /// </summary>
    public static readonly string[] SeriesKeys =
        [.. Enumerable.Range(0, RamReport.OutsideFamilies.Length + 1).Select(SeriesBrushKey), "HaictorStateEndedBrush"];

    /// <summary>Clé de la brosse d'une famille hors de HAICtor.</summary>
    public static string OutsideKey(int family) => SeriesKeys[family + 1];

    private int SeriesCount => SeriesKeys.Length - (_zoom ? 1 : 0);

    private static long Value(RamReport report, int series) =>
        series == 0 ? report.HaictorGroupBytes
        : series <= RamReport.OutsideFamilies.Length ? report.BytesOf(RamReport.OutsideFamilies[series - 1].Kind)
        : report.OthersBytes;

    private static double Gigabytes(long bytes) => (double)bytes / UsageBarViewModel.BytesPerGigabyte;

    /// <summary>
    /// Échelle (Go) en graduations rondes : RAM du PC en 4 graduations de 4 Go au moins, ou pic de HAICtor et Claude
    /// avec un pas de 1, 2, 2,5 ou 5 × 10^n.
    /// </summary>
    private (double Maximum, int Steps) Scale()
    {
        if (!_zoom && _reports[^1].PcTotalBytes > 0)
            return (Math.Max(4, Math.Ceiling(Gigabytes(_reports[^1].PcTotalBytes) / 4) * 4), 4);
        var peak = Math.Max(0.1, Gigabytes(_reports.Max(report => report.TotalBytes)));
        var step = NiceMaximum(peak / 4);
        var steps = (int)Math.Ceiling(peak / step - 1e-9);
        return (step * steps, steps);
    }

    private double X(Rect plot, DateTime time) =>
        plot.Right - plot.Width * Math.Clamp((_reports[^1].Time - time) / RamHistory.Span, 0, 1);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var plot = Plot;
        if (_reports.Count == 0 || plot.Width <= 0 || plot.Height <= 0)
            return;
        var (maximum, steps) = Scale();
        DrawValueAxis(dc, maximum, steps, value => UsageBarViewModel.GigabytesText(value, "0.##"));

        if (_reports.Count >= 2)
        {
            var lower = _reports.Select(_ => 0d).ToArray();
            for (var series = 0; series < SeriesCount; series++)
            {
                var upper = _reports.Select((report, i) => lower[i] + Gigabytes(Value(report, series))).ToArray();
                DrawArea(dc, plot, maximum, lower, upper, Resource(SeriesKeys[series]));
                lower = upper;
            }
        }

        DrawTimeAxis(dc, plot);
        if (_hovered is { } hovered)
        {
            var pen = new Pen(Resource("TextFillColorPrimaryBrush"), 1) { DashStyle = DashStyles.Dash };
            pen.Freeze();
            var x = Math.Round(X(plot, hovered.Time)) + 0.5;
            dc.DrawLine(pen, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
    }

    /// <summary>Aire entre deux courbes cumulées, et trait plein sur son bord haut.</summary>
    private void DrawArea(DrawingContext dc, Rect plot, double maximum, double[] lower, double[] upper, Brush brush)
    {
        Point Point(int i, double gigabytes) =>
            new(X(plot, _reports[i].Time), plot.Bottom - plot.Height * Math.Min(gigabytes, maximum) / maximum);

        var top = Enumerable.Range(0, _reports.Count).Select(i => Point(i, upper[i])).ToList();
        var figure = new PathFigure { StartPoint = top[0], IsClosed = true, IsFilled = true };
        figure.Segments.Add(new PolyLineSegment(top.Skip(1), false));
        figure.Segments.Add(new PolyLineSegment(Enumerable.Range(0, _reports.Count).Reverse().Select(i => Point(i, lower[i])), false));
        var area = new PathGeometry([figure]);
        area.Freeze();
        dc.PushOpacity(0.55);
        dc.DrawGeometry(brush, null, area);
        dc.Pop();

        var edge = new PathFigure { StartPoint = top[0] };
        edge.Segments.Add(new PolyLineSegment(top.Skip(1), true));
        var line = new PathGeometry([edge]);
        line.Freeze();
        var pen = new Pen(brush, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);
    }

    /// <summary>Repères "-10 min", "-5 min" et "Maintenant" sous la zone de tracé.</summary>
    private void DrawTimeAxis(DrawingContext dc, Rect plot)
    {
        var localizer = Localizer.Instance;
        var minutes = (int)RamHistory.Span.TotalMinutes;
        (double Fraction, string Label)[] marks =
        [
            (0, localizer.Format("-{0} min", minutes)),
            (0.5, localizer.Format("-{0} min", minutes / 2)),
            (1, localizer["Now"]),
        ];
        foreach (var (fraction, label) in marks)
        {
            var text = Text(label, muted: true);
            var x = Math.Clamp(plot.Left + plot.Width * fraction - text.Width / 2, plot.Left, plot.Right - text.Width);
            dc.DrawText(text, new Point(x, plot.Bottom + 4));
        }
    }

    private RamReport? Nearest(Point point)
    {
        var plot = Plot;
        if (_reports.Count == 0 || point.X < plot.Left - 4 || point.X > plot.Right + 4 || point.Y < plot.Top || point.Y > plot.Bottom)
            return null;
        return _reports.MinBy(report => Math.Abs(X(plot, report.Time) - point.X));
    }

    protected override string? HitText(Point point)
    {
        if (Nearest(point) is not { } report)
            return null;
        var localizer = Localizer.Instance;
        List<string> lines =
        [
            report.Time.ToString("T", CultureInfo.CurrentCulture),
            localizer.Format("{0}: {1}", localizer["HAICtor and its sessions"], UsageBarViewModel.MemoryText(report.HaictorGroupBytes)),
            .. RamReport.OutsideFamilies.Select(family =>
                localizer.Format("{0}: {1}", localizer[family.Label], UsageBarViewModel.MemoryText(report.BytesOf(family.Kind)))),
            localizer.Format("{0}: {1}", localizer["Other programs"], UsageBarViewModel.MemoryText(report.OthersBytes)),
        ];
        if (report.PcTotalBytes > 0)
            lines.Add(RamWindow.PcText(report));
        return string.Join(Environment.NewLine, lines);
    }

    protected override void OnHover(Point? point)
    {
        var hovered = point is { } p ? Nearest(p) : null;
        if (hovered == _hovered)
            return;
        _hovered = hovered;
        InvalidateVisual();
    }
}
