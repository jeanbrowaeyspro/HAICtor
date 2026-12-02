using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>
/// Calque posé sur le fil : surligne les occurrences de la recherche (<see cref="ChatSearch"/>) dans les textes
/// marqués <see cref="IsSearchableProperty"/> des éléments à l'écran, la courante d'une autre couleur, et amène
/// l'occurrence courante dans la partie visible du fil.
/// </summary>
public sealed class ChatSearchHighlighter : FrameworkElement
{
    /// <summary>Texte du fil où la recherche surligne : TextBox, TextBlock ou RichTextBox, objet affiché en contexte.</summary>
    public static readonly DependencyProperty IsSearchableProperty = DependencyProperty.RegisterAttached(
        "IsSearchable", typeof(bool), typeof(ChatSearchHighlighter), new PropertyMetadata(false));

    public static bool GetIsSearchable(DependencyObject element) => (bool)element.GetValue(IsSearchableProperty);

    public static void SetIsSearchable(DependencyObject element, bool value) => element.SetValue(IsSearchableProperty, value);

    private static readonly Brush MatchBrush = Frozen(Color.FromArgb(0x70, 0xF2, 0xC8, 0x1F));
    private static readonly Brush CurrentBrush = Frozen(Color.FromArgb(0xA0, 0xF5, 0x7C, 0x00));

    private readonly List<(Rect Rect, bool Current)> _marks = [];

    /// <summary>Rectangles surlignés, dans les coordonnées du calque ; vrai pour l'occurrence courante.</summary>
    internal IReadOnlyList<(Rect Rect, bool Current)> Marks => _marks;
    private ItemsControl? _thread;
    private ScrollViewer? _scroller;
    private ChatSearch? _search;
    private bool _pending;

    public ChatSearchHighlighter()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>Fil surveillé, sa barre de défilement et la recherche du chat affiché.</summary>
    internal void Attach(ItemsControl thread, ScrollViewer? scroller, ChatSearch? search)
    {
        _thread = thread;
        _scroller = scroller;
        _search = search;
        Refresh();
    }

    /// <summary>Surlignage recalculé une fois la mise en page faite (défilement, recherche, dépliage).</summary>
    internal void Refresh()
    {
        if (_pending)
            return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _pending = false;
            Redraw();
        });
    }

    /// <summary>Premier élément du fil visible en haut de la partie affichée, null sans élément.</summary>
    internal ChatItem? FirstVisibleItem()
    {
        if (_thread is null || Viewport() is not { } viewport)
            return null;
        foreach (var container in Containers())
        {
            var bounds = container.TransformToVisual(this).TransformBounds(new Rect(container.RenderSize));
            if (bounds.Bottom > viewport.Top)
                return container.DataContext as ChatItem;
        }
        return null;
    }

    /// <summary>
    /// Occurrence amenée vers le tiers haut de la partie visible du fil, si elle n'y est pas déjà : élément réalisé
    /// au besoin (fil virtualisé), puis position de l'occurrence dans son texte.
    /// </summary>
    internal void BringIntoView(ChatSearchMatch match, IList<ChatItem> items)
    {
        if (_thread is null || _scroller is null || Viewport() is not { } viewport)
            return;
        _thread.UpdateLayout();
        var index = items.IndexOf(match.Root);
        if (index < 0)
            return;
        if (_thread.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
        {
            if (ItemsPanel() is VirtualizingStackPanel panel)
                panel.BringIndexIntoViewPublic(index);
            _thread.UpdateLayout();
            if (_thread.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement realized)
                return;
            container = realized;
        }
        var target = MatchRect(container, match) ?? container.TransformToVisual(this).TransformBounds(new Rect(container.RenderSize));
        if (target.Top < viewport.Top || target.Bottom > viewport.Bottom)
        {
            _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset + target.Top - viewport.Top - viewport.Height / 3);
            _thread.UpdateLayout();
        }
        Refresh();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        foreach (var (rect, current) in _marks)
            drawing.DrawRectangle(current ? CurrentBrush : MatchBrush, null, rect);
    }

    private void Redraw()
    {
        _marks.Clear();
        if (_search is { IsOpen: true, Query.Length: > 0, Matches.Count: > 0 } search && Viewport() is { } viewport)
        {
            var current = search.Current;
            foreach (var container in Containers())
            {
                foreach (var element in Searchables(container))
                {
                    var text = TextOf(element);
                    var rank = 0;
                    foreach (var start in TextFinder.Find(text.Value, search.Query, search.Options))
                    {
                        var isCurrent = current is not null && element.DataContext == current.Source && rank == current.Rank;
                        rank++;
                        foreach (var rect in Rects(element, text, start, search.Query.Length))
                        {
                            var visible = Rect.Intersect(rect, viewport);
                            if (!visible.IsEmpty && visible.Width > 0)
                                _marks.Add((visible, isCurrent));
                        }
                    }
                }
            }
        }
        InvalidateVisual();
    }

    /// <summary>Rectangle de l'occurrence <paramref name="match"/> dans l'élément réalisé, null si introuvable.</summary>
    private Rect? MatchRect(FrameworkElement container, ChatSearchMatch match)
    {
        if (_search is null)
            return null;
        foreach (var element in Searchables(container))
        {
            if (element.DataContext != match.Source)
                continue;
            var text = TextOf(element);
            var starts = TextFinder.Find(text.Value, _search.Query, _search.Options);
            if (match.Rank < starts.Count && Rects(element, text, starts[match.Rank], match.Length).FirstOrDefault() is { IsEmpty: false } rect)
                return rect;
            return element.TransformToVisual(this).TransformBounds(new Rect(element.RenderSize));
        }
        return null;
    }

    /// <summary>Zone visible du fil (contenu de la barre de défilement), dans les coordonnées du calque.</summary>
    private Rect? Viewport()
    {
        if (_scroller?.Template?.FindName("PART_ScrollContentPresenter", _scroller) is not FrameworkElement presenter
            || presenter.ActualHeight <= 0)
            return null;
        return presenter.TransformToVisual(this).TransformBounds(new Rect(presenter.RenderSize));
    }

    private Panel? ItemsPanel() => _thread is null ? null : Descendants(_thread).OfType<VirtualizingStackPanel>().FirstOrDefault();

    /// <summary>Conteneurs réalisés du fil, dans l'ordre.</summary>
    private IEnumerable<FrameworkElement> Containers()
    {
        if (ItemsPanel() is not { } panel)
            yield break;
        foreach (UIElement child in panel.Children)
            if (child is FrameworkElement { Visibility: Visibility.Visible } container)
                yield return container;
    }

    /// <summary>Textes marqués à l'écran sous <paramref name="root"/> : les parties masquées (repliées) sont sautées.</summary>
    private static IEnumerable<FrameworkElement> Searchables(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(root, i) is not UIElement { Visibility: Visibility.Visible } child)
                continue;
            if (child is FrameworkElement element && GetIsSearchable(element))
            {
                yield return element;
                continue;
            }
            foreach (var descendant in Searchables(child))
                yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    /// <summary>
    /// Texte d'un élément tel que <see cref="ChatSearchText"/> le lit : celui d'un TextBox, ou celui d'un document
    /// (TextBlock, RichTextBox) avec un saut de ligne à chaque fin de paragraphe et à chaque saut de ligne forcé.
    /// </summary>
    private static ElementText TextOf(FrameworkElement element)
    {
        if (element is TextBox box)
            return new ElementText(box.Text, []);
        var (start, end) = element switch
        {
            TextBlock block => (block.ContentStart, block.ContentEnd),
            RichTextBox rich => (rich.Document.ContentStart, rich.Document.ContentEnd),
            _ => (null, null),
        };
        var builder = new StringBuilder();
        var runs = new List<(int Index, TextPointer Start)>();
        for (var pointer = start; pointer is not null && end is not null && pointer.CompareTo(end) < 0;
             pointer = pointer.GetNextContextPosition(LogicalDirection.Forward))
        {
            switch (pointer.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text:
                    runs.Add((builder.Length, pointer));
                    builder.Append(pointer.GetTextInRun(LogicalDirection.Forward));
                    break;
                case TextPointerContext.ElementStart when pointer.GetAdjacentElement(LogicalDirection.Forward) is LineBreak:
                case TextPointerContext.ElementEnd when pointer.GetAdjacentElement(LogicalDirection.Forward) is Paragraph:
                    builder.Append('\n');
                    break;
            }
        }
        return new ElementText(builder.ToString(), runs);
    }

    /// <summary>Rectangles d'un passage du texte, un par ligne affichée, dans les coordonnées du calque.</summary>
    private IEnumerable<Rect> Rects(FrameworkElement element, ElementText text, int start, int length)
    {
        var lines = new List<Rect>();
        for (var i = start; i < start + length; i++)
        {
            if (CharRect(element, text, i) is not { } rect)
                continue;
            if (lines.Count > 0 && Math.Abs(lines[^1].Top - rect.Top) < 1)
                lines[^1] = Rect.Union(lines[^1], rect);
            else
                lines.Add(rect);
        }
        var toOverlay = element.TransformToVisual(this);
        var bounds = new Rect(element.RenderSize);
        foreach (var line in lines)
        {
            var inside = Rect.Intersect(line, bounds);
            if (!inside.IsEmpty)
                yield return toOverlay.TransformBounds(inside);
        }
    }

    /// <summary>Rectangle d'un caractère dans l'élément, null pour un saut de ligne ajouté.</summary>
    private static Rect? CharRect(FrameworkElement element, ElementText text, int index)
    {
        if (element is TextBox box)
        {
            if (index >= box.Text.Length || box.Text[index] is '\n' or '\r')
                return null;
            var left = box.GetRectFromCharacterIndex(index);
            var right = box.GetRectFromCharacterIndex(index, trailingEdge: true);
            return left.IsEmpty || right.IsEmpty ? null : new Rect(left.Left, left.Top, Math.Max(0, right.Left - left.Left), left.Height);
        }
        if (text.Pointer(index) is not { } pointer || pointer.GetPositionAtOffset(1) is not { } next)
            return null;
        var from = pointer.GetCharacterRect(LogicalDirection.Forward);
        var to = next.GetCharacterRect(LogicalDirection.Backward);
        return from.IsEmpty || to.IsEmpty || to.Left < from.Left ? null : new Rect(from.Left, from.Top, to.Left - from.Left, from.Height);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Texte d'un élément et, pour un document, le début de chaque suite de caractères dans le texte.</summary>
    private sealed record ElementText(string Value, List<(int Index, TextPointer Start)> Runs)
    {
        /// <summary>Position devant le caractère <paramref name="index"/>, null pour un saut de ligne ajouté.</summary>
        public TextPointer? Pointer(int index)
        {
            for (var i = Runs.Count - 1; i >= 0; i--)
            {
                var (runIndex, start) = Runs[i];
                if (runIndex > index)
                    continue;
                var offset = index - runIndex;
                return offset < start.GetTextRunLength(LogicalDirection.Forward) ? start.GetPositionAtOffset(offset) : null;
            }
            return null;
        }
    }
}
