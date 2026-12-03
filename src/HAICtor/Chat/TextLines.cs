using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace HAICtor.Chat;

/// <summary>
/// Rectangles d'un passage de texte affiché, un par ligne, dans les coordonnées de l'élément qui l'affiche
/// (TextBox, ou TextBlock et RichTextBox par leurs positions) : surlignage de la recherche et de la sélection du fil.
/// </summary>
internal static class TextLines
{
    /// <summary>Lignes du passage de <paramref name="start"/> (inclus) à <paramref name="end"/> (exclu) d'un TextBox.</summary>
    public static IEnumerable<Rect> Of(TextBox box, int start, int end)
    {
        end = Math.Min(end, box.Text.Length);
        if (start >= end)
            yield break;
        var first = box.GetLineIndexFromCharacterIndex(start);
        var last = box.GetLineIndexFromCharacterIndex(end - 1);
        if (first < 0 || last < 0)
            yield break;
        for (var line = first; line <= last; line++)
        {
            var lineStart = box.GetCharacterIndexFromLineIndex(line);
            var from = Math.Max(start, lineStart);
            var to = Math.Min(end, lineStart + box.GetLineLength(line));
            while (to > from && box.Text[to - 1] is '\r' or '\n')
                to--;
            if (to <= from)
                continue;
            var left = box.GetRectFromCharacterIndex(from);
            var right = box.GetRectFromCharacterIndex(to - 1, trailingEdge: true);
            if (!left.IsEmpty && !right.IsEmpty && right.Left > left.Left)
                yield return new Rect(left.Left, left.Top, right.Left - left.Left, left.Height);
        }
    }

    /// <summary>Lignes du passage entre deux positions d'un même texte (TextBlock, RichTextBox).</summary>
    public static IEnumerable<Rect> Of(TextPointer start, TextPointer end)
    {
        for (TextPointer? line = start.GetInsertionPosition(LogicalDirection.Forward); line is not null && line.CompareTo(end) < 0;)
        {
            var next = NextLine(line, end);
            if (LineRect(line, next ?? end) is { } rect)
                yield return rect;
            line = next;
        }
    }

    /// <summary>Lignes ramenées aux limites de l'élément, dans les coordonnées de <paramref name="layer"/>.</summary>
    public static IEnumerable<Rect> ToLayer(FrameworkElement element, IEnumerable<Rect> lines, Visual layer)
    {
        var transform = element.TransformToVisual(layer);
        var bounds = new Rect(element.RenderSize);
        foreach (var line in lines)
        {
            var inside = Rect.Intersect(line, bounds);
            if (!inside.IsEmpty)
                yield return transform.TransformBounds(inside);
        }
    }

    /// <summary>
    /// Début de la ligne qui suit celle de <paramref name="line"/>, null au-delà de <paramref name="end"/>. Ligne
    /// inconnue de la mise en page (fin d'une cellule de tableau, d'un bloc) : première position qui n'est plus à la
    /// même hauteur.
    /// </summary>
    private static TextPointer? NextLine(TextPointer line, TextPointer end)
    {
        var next = line.GetLineStartPosition(1, out var moved);
        if (moved != 1 || next is null || next.CompareTo(line) <= 0)
        {
            var first = line.GetCharacterRect(LogicalDirection.Forward);
            for (next = line.GetNextInsertionPosition(LogicalDirection.Forward); next is not null && next.CompareTo(end) < 0;
                 next = next.GetNextInsertionPosition(LogicalDirection.Forward))
                if (!SameLine(next.GetCharacterRect(LogicalDirection.Forward), first))
                    break;
        }
        return next is not null && next.CompareTo(end) < 0 ? next : null;
    }

    /// <summary>
    /// Rectangle d'une ligne, de son début à <paramref name="end"/>, à la hauteur de ses deux bouts ; null pour une
    /// ligne vide.
    /// </summary>
    private static Rect? LineRect(TextPointer start, TextPointer end)
    {
        var left = start.GetCharacterRect(LogicalDirection.Forward);
        var right = end.GetCharacterRect(LogicalDirection.Backward);
        // Fin de ligne au début d'un paragraphe : la position d'avant est la fin du texte de la ligne.
        if (!SameLine(left, right) && end.GetNextInsertionPosition(LogicalDirection.Backward) is { } before && before.CompareTo(start) > 0)
            right = before.GetCharacterRect(LogicalDirection.Backward);
        if (!SameLine(left, right) || right.Left <= left.Left)
            return null;
        var top = Math.Min(left.Top, right.Top);
        return new Rect(left.Left, top, right.Left - left.Left, Math.Max(left.Bottom, right.Bottom) - top);
    }

    /// <summary>
    /// Deux caractères sur la même ligne affichée : leurs hauteurs se chevauchent. Une même ligne mêle des polices de
    /// tailles différentes (code en ligne, gras), donc des hauts différents.
    /// </summary>
    private static bool SameLine(Rect a, Rect b) => !a.IsEmpty && !b.IsEmpty && a.Top < b.Bottom - 1 && b.Top < a.Bottom - 1;
}
