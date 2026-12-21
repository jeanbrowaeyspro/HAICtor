using System.Windows;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.Stats;

namespace HAICtor.Statistics;

/// <summary>
/// Barres empilées par modèle, une par jour, semaine ou mois, en jetons. Modèle le plus consommé en bas, 2 px de fond
/// entre deux segments, extrémité haute arrondie. Info-bulle par colonne.
/// </summary>
public sealed class StackedBarChart : ChartBase
{
    public static readonly DependencyProperty ReportProperty = DependencyProperty.Register(nameof(Report), typeof(StatisticsReport),
        typeof(StackedBarChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Gap = 2;
    private const double Radius = 4;

    public StatisticsReport? Report
    {
        get => (StatisticsReport?)GetValue(ReportProperty);
        set => SetValue(ReportProperty, value);
    }

    private double Maximum => NiceMaximum(Report?.Bars.Max(bar => bar.Total) ?? 0);

    private double SlotWidth => Report is { Bars.Count: > 0 } report ? Plot.Width / report.Bars.Count : 0;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var plot = Plot;
        if (Report is not { Bars.Count: > 0 } report || plot.Width <= 0 || plot.Height <= 0)
            return;
        var maximum = Maximum;
        DrawValueAxis(dc, maximum, 4, value => TokenFormat.Short(value));

        var slot = SlotWidth;
        var width = Math.Max(2, Math.Min(32, slot * 0.6));
        var surface = Surface;
        for (var i = 0; i < report.Bars.Count; i++)
        {
            var bar = report.Bars[i];
            var left = plot.Left + slot * i + (slot - width) / 2;
            var bottom = plot.Bottom;
            var top = plot.Bottom - plot.Height * bar.Total / maximum;
            var last = Enumerable.Range(0, bar.Values.Count).LastOrDefault(f => bar.Values[f] > 0, -1);
            for (var f = 0; f < bar.Values.Count; f++)
            {
                var value = bar.Values[f];
                if (value <= 0)
                    continue;
                var height = plot.Height * value / maximum;
                var rect = new Rect(left, Math.Max(top, bottom - height), width, Math.Min(height, bottom - top));
                if (f == last)
                    dc.DrawGeometry(SeriesBrush(report.Models[f].Color), null, TopRounded(rect, Radius));
                else
                {
                    dc.DrawRectangle(SeriesBrush(report.Models[f].Color), null, rect);
                    if (rect.Height > Gap * 2)
                        dc.DrawRectangle(surface, null, new Rect(left, rect.Top, width, Gap));
                }
                bottom -= height;
            }
        }

        // Libellés de l'axe horizontal : un sur n, pour ne jamais se chevaucher.
        var widest = report.Bars.Max(bar => Text(bar.Label, muted: true).Width) + 8;
        var every = Math.Max(1, (int)Math.Ceiling(widest / slot));
        for (var i = report.Bars.Count - 1; i >= 0; i -= every)
        {
            var text = Text(report.Bars[i].Label, muted: true);
            var x = Math.Clamp(plot.Left + slot * (i + 0.5) - text.Width / 2, plot.Left - PlotMargin.Left / 2, ActualWidth - text.Width);
            dc.DrawText(text, new Point(x, plot.Bottom + 4));
        }
    }

    protected override string? HitText(Point point)
    {
        var plot = Plot;
        if (Report is not { Bars.Count: > 0 } report || !plot.Contains(point) || SlotWidth <= 0)
            return null;
        var bar = report.Bars[Math.Clamp((int)((point.X - plot.Left) / SlotWidth), 0, report.Bars.Count - 1)];
        var localizer = Localizer.Instance;
        var lines = new List<string>
        {
            bar.Label,
            localizer.Format("{0} tokens", TokenFormat.Short(bar.Total)),
        };
        for (var f = bar.Values.Count - 1; f >= 0; f--)
            if (bar.Values[f] > 0)
                lines.Add("  " + localizer.Format("{0}: {1}", report.Models[f].Name, TokenFormat.Short(bar.Values[f])));
        return string.Join(Environment.NewLine, lines);
    }
}
