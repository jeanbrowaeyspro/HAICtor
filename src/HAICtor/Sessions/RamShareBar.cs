using System.Windows;
using System.Windows.Media;

namespace HAICtor.Sessions;

/// <summary>
/// Barre horizontale de la RAM du PC, découpée par famille (brosse du thème, octets), extrémités arrondies,
/// 2 px de fond entre deux parts. Les couleurs sont relues à chaque dessin.
/// </summary>
public sealed class RamShareBar : FrameworkElement
{
    private const double Gap = 2;

    private IReadOnlyList<(string BrushKey, long Bytes)> _parts = [];

    public void Show(IReadOnlyList<(string BrushKey, long Bytes)> parts)
    {
        _parts = parts;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var total = _parts.Sum(part => part.Bytes);
        var bounds = new Rect(RenderSize);
        if (total <= 0 || bounds.Width <= 0)
            return;
        dc.PushClip(new RectangleGeometry(bounds, bounds.Height / 2, bounds.Height / 2));
        var surface = TryFindResource("ApplicationBackgroundBrush") as Brush ?? Brushes.Transparent;
        var left = 0d;
        foreach (var (key, bytes) in _parts.Where(part => part.Bytes > 0))
        {
            var width = bounds.Width * bytes / total;
            dc.DrawRectangle(TryFindResource(key) as Brush ?? Brushes.Gray, null, new Rect(left, 0, width, bounds.Height));
            if (left > 0)
                dc.DrawRectangle(surface, null, new Rect(left, 0, Gap, bounds.Height));
            left += width;
        }
        dc.Pop();
    }
}
