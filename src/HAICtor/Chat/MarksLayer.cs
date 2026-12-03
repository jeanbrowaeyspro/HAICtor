using System.Windows;
using System.Windows.Media;

namespace HAICtor.Chat;

/// <summary>Calque posé sur le fil, transparent à la souris : rectangles pleins dessinés par-dessus le texte.</summary>
public sealed class MarksLayer : FrameworkElement
{
    private readonly List<(Rect Rect, Brush Brush)> _marks = [];

    public MarksLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>Rectangles dessinés, dans les coordonnées du calque.</summary>
    internal IReadOnlyList<(Rect Rect, Brush Brush)> Marks => _marks;

    /// <summary>Remplace les rectangles dessinés.</summary>
    internal void Show(IEnumerable<(Rect Rect, Brush Brush)> marks)
    {
        var shown = marks.ToList();
        if (shown.Count == 0 && _marks.Count == 0)
            return;
        _marks.Clear();
        _marks.AddRange(shown);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        foreach (var (rect, brush) in _marks)
            drawing.DrawRectangle(brush, null, rect);
    }
}
