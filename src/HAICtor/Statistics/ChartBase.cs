using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace HAICtor.Statistics;

/// <summary>
/// Socle des graphiques des statistiques : zone de tracé, grille discrète, textes aux couleurs du thème, info-bulle
/// qui suit la souris. Les couleurs sont relues à chaque dessin : <see cref="FrameworkElement.InvalidateVisual"/>
/// après un changement de thème suffit.
/// </summary>
public abstract class ChartBase : FrameworkElement
{
    /// <summary>Marges de la zone de tracé : libellés de l'axe vertical à gauche, de l'axe horizontal en bas.</summary>
    protected static readonly Thickness PlotMargin = new(56, 8, 8, 24);

    private readonly ToolTip _toolTip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };

    protected ChartBase()
    {
        ToolTip = _toolTip;
        ToolTipService.SetInitialShowDelay(this, 0);
        ToolTipService.SetBetweenShowDelay(this, 0);
        ToolTipService.SetShowDuration(this, int.MaxValue);
        _toolTip.Opened += (_, _) => _toolTip.Visibility = _toolTip.Content is null ? Visibility.Collapsed : Visibility.Visible;
        // Zone de survol plus large que les marques : toute la surface répond.
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    protected Rect Plot => new(PlotMargin.Left, PlotMargin.Top,
        Math.Max(0, ActualWidth - PlotMargin.Left - PlotMargin.Right), Math.Max(0, ActualHeight - PlotMargin.Top - PlotMargin.Bottom));

    protected Brush Resource(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Clé de la brosse de la série <paramref name="index"/> dans les ressources du thème.</summary>
    public static string SeriesBrushKey(int index) => $"HaictorSeries{index + 1}Brush";

    protected Brush SeriesBrush(int index) => Resource(SeriesBrushKey(index));

    /// <summary>Fond de la surface du graphique : sert aussi d'espace de 2 px entre deux marques.</summary>
    protected Brush Surface => Resource("ApplicationBackgroundBrush");

    protected override void OnRender(DrawingContext dc)
    {
        // Fond transparent qui capte la souris sur toute la surface.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
    }

    /// <summary>Grille horizontale et libellés de l'axe vertical, de 0 à <paramref name="maximum"/>.</summary>
    protected void DrawValueAxis(DrawingContext dc, double maximum, int steps, Func<double, string> format)
    {
        var plot = Plot;
        var grid = new Pen(Resource("HaictorChartGridBrush"), 1);
        grid.Freeze();
        for (var i = 0; i <= steps; i++)
        {
            var value = maximum * i / steps;
            var y = Math.Round(plot.Bottom - plot.Height * i / steps) + 0.5;
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var text = Text(format(value), muted: true);
            dc.DrawText(text, new Point(plot.Left - 8 - text.Width, y - text.Height / 2));
        }
    }

    /// <summary>Texte aux couleurs du thème, jamais à la couleur d'une série.</summary>
    protected FormattedText Text(string text, bool muted = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this) ?? new FontFamily("Segoe UI"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11,
            muted ? Resource("HaictorMutedTextBrush") : Resource("TextFillColorPrimaryBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Rectangle aux coins du haut arrondis (extrémité de la barre), base droite sur l'axe.</summary>
    protected static Geometry TopRounded(Rect rect, double radius)
    {
        radius = Math.Min(radius, Math.Min(rect.Width / 2, rect.Height));
        if (radius <= 0)
            return new RectangleGeometry(rect);
        var figure = new PathFigure { StartPoint = rect.BottomLeft, IsClosed = true };
        figure.Segments.Add(new LineSegment(new Point(rect.Left, rect.Top + radius), false));
        figure.Segments.Add(new ArcSegment(new Point(rect.Left + radius, rect.Top), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false));
        figure.Segments.Add(new LineSegment(new Point(rect.Right - radius, rect.Top), false));
        figure.Segments.Add(new ArcSegment(new Point(rect.Right, rect.Top + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false));
        figure.Segments.Add(new LineSegment(rect.BottomRight, false));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>Maximum arrondi pour une grille lisible (1, 2 ou 5 × 10^n).</summary>
    protected static double NiceMaximum(double value)
    {
        if (value <= 0)
            return 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in new[] { 1, 2, 2.5, 5, 10 })
            if (step * magnitude >= value)
                return step * magnitude;
        return 10 * magnitude;
    }

    /// <summary>Texte de l'info-bulle sous la souris, null : aucune.</summary>
    protected abstract string? HitText(Point point);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = e.GetPosition(this);
        var text = HitText(point);
        _toolTip.Content = text;
        _toolTip.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _toolTip.PlacementTarget = this;
        _toolTip.HorizontalOffset = point.X + 14;
        _toolTip.VerticalOffset = point.Y + 14;
        OnHover(point);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _toolTip.IsOpen = false;
        OnHover(null);
    }

    /// <summary>Survol (repère vertical d'une courbe, par exemple), null : souris sortie.</summary>
    protected virtual void OnHover(Point? point)
    {
    }
}
