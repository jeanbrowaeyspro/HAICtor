using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HAICtor.Core.Chat;

namespace HAICtor.Chat;

/// <summary>
/// Sélection du texte à travers plusieurs bulles du fil : glisser d'une bulle à l'autre (le fil défile au bord), ou
/// Maj+clic dans une autre bulle. La sélection est retenue par message (début, fin, position dans le texte), si bien
/// qu'une bulle qui revient à l'écran (fil virtualisé) la retrouve. Ctrl+C ou "Copier" copie le texte affiché des
/// messages, une ligne vide entre deux messages. Dans une seule bulle, la sélection reste celle de WPF. Sur plusieurs,
/// elle est dessinée sur un calque posé sur le fil : WPF ne dessine pas la sélection d'une bulle qui n'a pas eu le
/// focus depuis.
/// </summary>
public sealed class ThreadSelection
{
    /// <summary>Texte de bulle sélectionnable à travers le fil : TextBox (message) ou MarkdownViewer (réponse).</summary>
    public static readonly DependencyProperty IsSelectableProperty = DependencyProperty.RegisterAttached(
        "IsSelectable", typeof(bool), typeof(ThreadSelection), new PropertyMetadata(false, OnIsSelectableChanged));

    public static bool GetIsSelectable(DependencyObject element) => (bool)element.GetValue(IsSelectableProperty);

    public static void SetIsSelectable(DependencyObject element, bool value) => element.SetValue(IsSelectableProperty, value);

    /// <summary>Sélection du fil, transmise aux bulles qu'il contient.</summary>
    private static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
        "Owner", typeof(ThreadSelection), typeof(ThreadSelection), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>Position qui désigne la fin du texte d'une bulle.</summary>
    private const int End = int.MaxValue;

    /// <summary>Défilement du fil quand la souris dépasse son bord pendant la sélection : période et pas maximal.</summary>
    private static readonly TimeSpan ScrollPeriod = TimeSpan.FromMilliseconds(30);
    private const double MaxScrollStep = 40;

    private readonly ItemsControl _thread;
    private readonly Func<ScrollViewer?> _scroller;
    private readonly MarksLayer _layer;
    private readonly DispatcherTimer _autoScroll;
    private Endpoint? _anchor;
    private Endpoint? _focus;
    private bool _dragging;
    private bool _pending;

    /// <summary>Sélection du fil <paramref name="thread"/>, dessinée sur <paramref name="layer"/> quand elle couvre plusieurs messages.</summary>
    public ThreadSelection(ItemsControl thread, Func<ScrollViewer?> scroller, MarksLayer layer)
    {
        _thread = thread;
        _scroller = scroller;
        _layer = layer;
        _autoScroll = new DispatcherTimer(ScrollPeriod, DispatcherPriority.Input, OnAutoScroll, thread.Dispatcher) { IsEnabled = false };
        thread.SetValue(OwnerProperty, this);
        thread.PreviewMouseLeftButtonDown += OnMouseDown;
        thread.PreviewMouseMove += OnMouseMove;
        thread.PreviewMouseLeftButtonUp += (_, _) => EndDrag();
        // La bulle de départ perd aussi la souris quand le fil la prend : l'événement remonte jusqu'au fil.
        thread.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource == thread)
                EndDrag();
        };
        thread.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Refresh()));
        thread.PreviewMouseRightButtonDown += OnRightMouseDown;
        thread.PreviewKeyDown += OnKeyDown;
        CommandManager.AddPreviewCanExecuteHandler(thread, OnCanCopy);
        CommandManager.AddPreviewExecutedHandler(thread, OnCopy);
    }

    /// <summary>Extrémité de la sélection : message et position dans le texte de sa bulle.</summary>
    private sealed record Endpoint(ChatItem Item, int Offset);

    /// <summary>Sélection qui couvre au moins deux messages : c'est elle, et non celle de WPF, que l'on copie.</summary>
    internal bool SpansItems => Bounds() is { } bounds && bounds.First.Index != bounds.Last.Index;

    /// <summary>Texte copié : celui affiché dans les bulles sélectionnées, une ligne vide entre deux messages.</summary>
    internal string Text()
    {
        if (Bounds() is not { } bounds)
            return "";
        var parts = new List<string>();
        for (var index = bounds.First.Index; index <= bounds.Last.Index; index++)
        {
            if (_thread.Items[index] is not ChatItem item || Part(item, bounds) is not { } part)
                continue;
            var text = Slice(item, part.Start, part.End).ReplaceLineEndings("\r\n").TrimEnd('\r', '\n');
            if (text.Trim().Length > 0)
                parts.Add(text);
        }
        return string.Join("\r\n\r\n", parts);
    }

    /// <summary>Rectangles de la sélection dessinés sur le calque, dans ses coordonnées.</summary>
    internal IReadOnlyList<(Rect Rect, Brush Brush)> Marks => _layer.Marks;

    /// <summary>Sélection posée de <paramref name="from"/> à <paramref name="to"/> (positions dans le texte des bulles).</summary>
    internal void Select(ChatItem from, int fromOffset, ChatItem to, int toOffset)
    {
        _anchor = new Endpoint(from, fromOffset);
        _focus = new Endpoint(to, toOffset);
        Apply();
    }

    private static void OnIsSelectableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBoxBase box || e.NewValue is not true)
            return;
        // Bulle qui revient à l'écran : la sélection y est redessinée.
        box.Loaded += (_, _) => (box.GetValue(OwnerProperty) as ThreadSelection)?.Refresh();
    }

    /// <summary>Sélection redessinée une fois la mise en page faite (défilement, bulle qui revient à l'écran).</summary>
    private void Refresh()
    {
        if (_pending)
            return;
        _pending = true;
        _thread.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _pending = false;
            if (SpansItems)
                Apply();
            else
                _layer.Show([]);
        });
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(_thread);
        var hit = At(point);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _anchor is not null && hit is not null && (hit.Item != _anchor.Item || SpansItems))
        {
            e.Handled = true;
            _focus = hit;
            Apply();
            StartDrag();
            return;
        }
        var box = hit is null ? null : BoxOf(hit.Item);
        _anchor = box is not null && Contains(box, e.GetPosition(box)) ? hit : null;
        _focus = null;
        _layer.Show([]);
        foreach (var other in Boxes())
            if (other != box)
                Clear(other);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _anchor is null)
            return;
        var point = e.GetPosition(_thread);
        if (!_dragging)
        {
            if (At(point) is not { } hit || hit.Item == _anchor.Item)
                return;
            StartDrag();
        }
        e.Handled = true;
        Track(point);
    }

    /// <summary>Clic droit dans la sélection : elle reste, pour "Copier" du menu.</summary>
    private void OnRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SpansItems && At(e.GetPosition(_thread)) is { } hit && Bounds() is { } bounds && Part(hit.Item, bounds) is not null)
            e.Handled = true;
    }

    /// <summary>Touche autre que la copie : la sélection redevient celle de la bulle qui a le focus.</summary>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!SpansItems || e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.System
            || ApplicationCommands.Copy.InputGestures.OfType<KeyGesture>().Any(gesture => gesture.Matches(sender, e)))
            return;
        if (Boxes().FirstOrDefault(box => box.IsKeyboardFocusWithin) is { } focused)
            ApplyTo(focused);
        _anchor = _focus = null;
        _layer.Show([]);
    }

    private void OnCanCopy(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy || !SpansItems)
            return;
        e.CanExecute = true;
        e.Handled = true;
    }

    private void OnCopy(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy || !SpansItems)
            return;
        e.Handled = true;
        try
        {
            Clipboard.SetText(Text());
        }
        catch (ExternalException)
        {
            // Presse-papiers occupé par un autre programme : rien n'est copié, comme dans une bulle seule.
        }
    }

    /// <summary>La sélection passe au fil : la bulle de départ perd la souris et sa propre sélection en cours.</summary>
    private void StartDrag()
    {
        _dragging = true;
        _thread.CaptureMouse();
    }

    private void EndDrag()
    {
        if (!_dragging)
            return;
        _dragging = false;
        _autoScroll.Stop();
        if (_thread.IsMouseCaptured)
            _thread.ReleaseMouseCapture();
        // Focus dans une bulle sélectionnée à l'écran : Ctrl+C passe par le fil.
        if (_focus is not null && BoxOf(_focus.Item) is { } box)
            box.Focus();
    }

    /// <summary>Fin de la sélection amenée sous la souris ; au-delà du bord du fil, il défile.</summary>
    private void Track(Point point)
    {
        if (ViewportBounds() is not { } viewport)
            return;
        var inside = new Point(Math.Clamp(point.X, viewport.Left, viewport.Right - 1), Math.Clamp(point.Y, viewport.Top + 1, viewport.Bottom - 1));
        if (At(inside) is { } hit)
        {
            _focus = hit;
            Apply();
        }
        _autoScroll.IsEnabled = point.Y < viewport.Top || point.Y > viewport.Bottom;
    }

    private void OnAutoScroll(object? sender, EventArgs e)
    {
        if (!_dragging || _scroller() is not { } scroller || ViewportBounds() is not { } viewport)
        {
            _autoScroll.Stop();
            return;
        }
        var point = Mouse.GetPosition(_thread);
        var beyond = point.Y < viewport.Top ? point.Y - viewport.Top : point.Y > viewport.Bottom ? point.Y - viewport.Bottom : 0;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + Math.Clamp(beyond, -MaxScrollStep, MaxScrollStep));
        _thread.UpdateLayout();
        Track(point);
    }

    /// <summary>Zone visible du fil, dans les coordonnées de <paramref name="target"/> (le fil par défaut).</summary>
    private Rect? ViewportBounds(Visual? target = null) =>
        ThreadLayout.Viewport(_scroller()) is { } presenter
            ? presenter.TransformToVisual(target ?? _thread).TransformBounds(new Rect(presenter.RenderSize))
            : null;

    /// <summary>
    /// Message à la hauteur de <paramref name="point"/> (coordonnées du fil), le plus proche entre deux messages, et
    /// position dans le texte de sa bulle : début au-dessus d'elle, fin en dessous.
    /// </summary>
    private Endpoint? At(Point point)
    {
        FrameworkElement? nearest = null;
        var distance = double.MaxValue;
        foreach (var container in ThreadLayout.Containers(_thread))
        {
            var bounds = container.TransformToVisual(_thread).TransformBounds(new Rect(container.RenderSize));
            var gap = point.Y < bounds.Top ? bounds.Top - point.Y : point.Y > bounds.Bottom ? point.Y - bounds.Bottom : 0;
            if (gap < distance)
                (nearest, distance) = (container, gap);
        }
        if (nearest?.DataContext is not ChatItem item)
            return null;
        return new Endpoint(item, BoxOf(item) is { } box ? OffsetAt(box, _thread.TranslatePoint(point, box)) : 0);
    }

    private static bool Contains(FrameworkElement element, Point point) => new Rect(element.RenderSize).Contains(point);

    /// <summary>Position dans le texte de la bulle la plus proche de <paramref name="point"/> (coordonnées de la bulle).</summary>
    private static int OffsetAt(TextBoxBase box, Point point)
    {
        if (point.Y < 0)
            return 0;
        if (point.Y > box.ActualHeight)
            return End;
        point.X = Math.Clamp(point.X, 0, Math.Max(0, box.ActualWidth - 1));
        switch (box)
        {
            case TextBox text:
                var index = text.GetCharacterIndexFromPoint(point, snapToText: true);
                if (index < 0)
                    return 0;
                var leading = text.GetRectFromCharacterIndex(index);
                var trailing = text.GetRectFromCharacterIndex(index, trailingEdge: true);
                return point.X > (leading.Left + trailing.Left) / 2 ? index + 1 : index;
            case RichTextBox rich when rich.GetPositionFromPoint(point, snapToText: true) is { } position:
                return rich.Document.ContentStart.GetOffsetToPosition(position);
            default:
                return 0;
        }
    }

    /// <summary>Extrémités dans l'ordre du fil, avec leur rang ; null sans sélection ou si un message a disparu.</summary>
    private ((int Index, int Offset) First, (int Index, int Offset) Last)? Bounds()
    {
        if (_anchor is null || _focus is null)
            return null;
        var anchor = (Index: _thread.Items.IndexOf(_anchor.Item), _anchor.Offset);
        var focus = (Index: _thread.Items.IndexOf(_focus.Item), _focus.Offset);
        if (anchor.Index < 0 || focus.Index < 0)
            return null;
        return anchor.CompareTo(focus) <= 0 ? (anchor, focus) : (focus, anchor);
    }

    /// <summary>Partie sélectionnée du texte d'un message, null hors de la sélection.</summary>
    private (int Start, int End)? Part(ChatItem item, ((int Index, int Offset) First, (int Index, int Offset) Last) bounds)
    {
        var index = _thread.Items.IndexOf(item);
        if (index < bounds.First.Index || index > bounds.Last.Index)
            return null;
        return (index == bounds.First.Index ? bounds.First.Offset : 0, index == bounds.Last.Index ? bounds.Last.Offset : End);
    }

    /// <summary>
    /// Sélection montrée dans les bulles à l'écran : celle de WPF dans une seule bulle ; sur plusieurs, rectangles du
    /// calque coupés à la zone visible, la sélection de WPF vidée pour ne pas surligner deux fois.
    /// </summary>
    private void Apply()
    {
        if (Bounds() is not { } bounds || bounds.First.Index == bounds.Last.Index)
        {
            _layer.Show([]);
            foreach (var box in Boxes())
                ApplyTo(box);
            return;
        }
        var marks = new List<(Rect, Brush)>();
        var viewport = ViewportBounds(_layer);
        foreach (var box in Boxes())
        {
            Clear(box);
            if (viewport is not { } visible || box.DataContext is not ChatItem item || Part(item, bounds) is not { } part)
                continue;
            var brush = Highlight(box);
            foreach (var line in TextLines.ToLayer(box, Lines(box, part.Start, part.End), _layer))
            {
                var shown = Rect.Intersect(line, visible);
                if (!shown.IsEmpty && shown.Width > 0)
                    marks.Add((shown, brush));
            }
        }
        _layer.Show(marks);
    }

    /// <summary>Lignes affichées du texte d'une bulle entre deux positions, dans ses coordonnées.</summary>
    private static IEnumerable<Rect> Lines(TextBoxBase box, int start, int end) => box switch
    {
        TextBox text => TextLines.Of(text, start, end),
        RichTextBox rich => TextLines.Of(Position(rich.Document, start), Position(rich.Document, end)),
        _ => [],
    };

    /// <summary>Couleur de la sélection de WPF dans la bulle (pinceau et opacité de la sélection).</summary>
    private static Brush Highlight(TextBoxBase box)
    {
        var brush = (box.SelectionBrush ?? SystemColors.HighlightBrush).CloneCurrentValue();
        brush.Opacity *= box.SelectionOpacity;
        brush.Freeze();
        return brush;
    }

    private void ApplyTo(TextBoxBase box)
    {
        if (box.DataContext is ChatItem item && Bounds() is { } bounds && Part(item, bounds) is { } part)
            Select(box, part.Start, part.End);
        else
            Clear(box);
    }

    private static void Select(TextBoxBase box, int start, int end)
    {
        switch (box)
        {
            case TextBox text:
                start = Math.Min(start, text.Text.Length);
                text.Select(start, Math.Min(end, text.Text.Length) - start);
                break;
            case RichTextBox rich:
                rich.Selection.Select(Position(rich.Document, start), Position(rich.Document, end));
                break;
        }
    }

    private static void Clear(TextBoxBase box)
    {
        switch (box)
        {
            case TextBox { SelectionLength: > 0 } text:
                text.Select(text.SelectionStart, 0);
                break;
            case RichTextBox { Selection.IsEmpty: false } rich:
                rich.Selection.Select(rich.Selection.Start, rich.Selection.Start);
                break;
        }
    }

    private static TextPointer Position(FlowDocument document, int offset) =>
        offset == End ? document.ContentEnd : document.ContentStart.GetPositionAtOffset(offset) ?? document.ContentEnd;

    /// <summary>
    /// Texte affiché d'un message entre deux positions : celui de sa bulle si elle est à l'écran, sinon rendu à
    /// nouveau. Message replié pris en entier quand la sélection va jusqu'à sa fin.
    /// </summary>
    private string Slice(ChatItem item, int start, int end)
    {
        switch (item)
        {
            case ChatPromptItem { HasText: true } prompt:
                var text = end == End ? prompt.Text : prompt.DisplayText;
                start = Math.Min(start, text.Length);
                return text[start..Math.Min(end, text.Length)];
            case ChatReplyItem reply:
                var document = (BoxOf(reply) as RichTextBox)?.Document ?? MarkdownRenderer.Render(reply.Markdown, ChatText.Size);
                return new TextRange(Position(document, start), Position(document, end)).Text;
            default:
                return "";
        }
    }

    /// <summary>Bulles sélectionnables à l'écran.</summary>
    private IEnumerable<TextBoxBase> Boxes() =>
        ThreadLayout.Containers(_thread).SelectMany(container => ThreadLayout.Marked(container, GetIsSelectable)).OfType<TextBoxBase>();

    private TextBoxBase? BoxOf(ChatItem item) => Boxes().FirstOrDefault(box => box.DataContext == item);
}
