using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HAICtor.Terminal.Emulation;
using HAICtor.Terminal.Input;

namespace HAICtor.Terminal.Controls;

/// <summary>
/// Contrôle WPF de terminal : affiche la sortie d'une <see cref="ITerminalConnection"/> à travers l'émulateur VT,
/// envoie le clavier, gère la sélection, le copier / coller, l'historique et le redimensionnement.
/// </summary>
public class TerminalControl : UserControl
{
    private const int WheelLines = 3;
    private const string WordDelimiters = " \t()[]{}<>'\"`,;|";

    private readonly TerminalView _view;
    private readonly ScrollBar _scrollBar;
    private ITerminalConnection? _connection;
    private static readonly TimeSpan MinRenderInterval = TimeSpan.FromMilliseconds(100);

    private readonly DispatcherTimer _renderTimer = new(DispatcherPriority.Render);
    private int _renderPending;
    private long _lastRender;
    private long _lastTotalLines;
    private CellPosition? _anchor;
    private bool _selecting;

    public TerminalControl()
    {
        Emulator = new TerminalEmulator();
        Emulator.Response += text => _connection?.Write(text);
        _view = new TerminalView { Emulator = Emulator };
        _scrollBar = new ScrollBar { Orientation = Orientation.Vertical, SmallChange = 1, Minimum = 0 };
        _scrollBar.Scroll += (_, _) => ScrollTo((int)Math.Round(_scrollBar.Maximum - _scrollBar.Value));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_scrollBar, 1);
        grid.Children.Add(_view);
        grid.Children.Add(_scrollBar);
        Content = grid;

        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New");
        FontSize = 14;
        Palette = TerminalPalette.Dark;
        _view.SetFont(FontFamily, FontSize);
        _view.SizeChanged += (_, _) => UpdateGridSize();
        _renderTimer.Tick += (_, _) => RenderSoon();
        // Sortie arrivée pendant que le terminal était caché : affichée dès qu'il réapparaît.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && Volatile.Read(ref _renderPending) == 1)
            {
                Render();
            }
        };
    }

    /// <summary>Émulateur qui contient la grille et l'historique.</summary>
    public TerminalEmulator Emulator { get; }

    public TerminalPalette Palette
    {
        get => _view.Palette;
        set
        {
            _view.Palette = value;
            Background = new SolidColorBrush(value.Background);
            _view.InvalidateVisual();
        }
    }

    /// <summary>Délai entre le texte et la validation (Entrée) dans <see cref="SendTextAsync"/>.</summary>
    public TimeSpan SubmitDelay { get; set; } = TimeSpan.FromMilliseconds(80);

    /// <summary>Menu ouvert par le clic droit quand du texte est sélectionné ; sans menu, le clic droit copie la sélection.</summary>
    public ContextMenu? SelectionMenu { get; set; }

    /// <summary>Exécution du texte sélectionné demandée (Ctrl+Maj+Entrée ou <see cref="RequestRunSelection"/>), texte en argument.</summary>
    public event EventHandler<string>? RunSelectionRequested;

    /// <summary>Transmet la sélection à <see cref="RunSelectionRequested"/> ; false s'il n'y a ni sélection ni abonné.</summary>
    public bool RequestRunSelection()
    {
        var text = GetSelectedText().Trim();
        if (text.Length == 0 || RunSelectionRequested is not { } handler)
        {
            return false;
        }

        ClearSelection();
        handler(this, text);
        return true;
    }

    public int Columns => Emulator.Columns;

    public int Rows => Emulator.Rows;

    /// <summary>Relie le contrôle à une connexion (session de pseudo-console) ; la taille courante lui est transmise.</summary>
    public void Attach(ITerminalConnection connection)
    {
        Detach();
        _connection = connection;
        connection.OutputReceived += OnOutputReceived;
        connection.Resize(Emulator.Columns, Emulator.Rows);
    }

    public void Detach()
    {
        if (_connection is not null)
        {
            _connection.OutputReceived -= OnOutputReceived;
            _connection = null;
        }
    }

    /// <summary>Longueur à partir de laquelle un texte d'une ligne est collé plutôt que tapé.</summary>
    public const int PasteThreshold = 200;

    /// <summary>
    /// Envoie du texte comme si l'utilisateur le tapait (commande /compact, /model, commentaire...).
    /// Un texte sur plusieurs lignes ou long passe par le collage, comme un texte validé quand le programme accepte le
    /// collage encadré : tapé d'un bloc, Claude Code pourrait le prendre avec l'Entrée qui suit pour un collage, et
    /// l'Entrée deviendrait un saut de ligne. <paramref name="submit"/> ajoute Entrée après un délai qui croît avec la
    /// longueur (jusqu'à dix fois <see cref="SubmitDelay"/>), le temps que le programme prenne tout le collage.
    /// </summary>
    public async Task SendTextAsync(string text, bool submit = false)
    {
        if (text.Contains('\n') || text.Contains('\r') || text.Length >= PasteThreshold
            || (submit && text.Length > 0 && Emulator.BracketedPaste))
        {
            Paste(text);
        }
        else
        {
            Send(text);
        }

        if (submit)
        {
            await Task.Delay(SubmitDelay * Math.Min(10, 1 + text.Length / 2000.0));
            Send("\r");
        }
    }

    /// <summary>Colle du texte : fins de ligne en retour chariot, encadré si le programme accepte le collage encadré.</summary>
    public void Paste(string text)
    {
        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        if (Emulator.BracketedPaste)
        {
            text = $"\e[200~{text.Replace("\e", string.Empty)}\e[201~";
        }

        Send(text);
    }

    /// <summary>Texte sélectionné, ou chaîne vide.</summary>
    public string GetSelectedText()
    {
        if (_view.Selection is not { } selection)
        {
            return string.Empty;
        }

        lock (Emulator.SyncRoot)
        {
            return Emulator.GetText(ToTerminalPosition(selection.Start), ToTerminalPosition(selection.End));
        }
    }

    /// <summary>Copie la sélection dans le presse-papiers ; retourne false s'il n'y a rien à copier.</summary>
    public bool CopySelection()
    {
        var text = GetSelectedText();
        if (text.Length == 0)
        {
            return false;
        }

        TryClipboard(() => Clipboard.SetText(text));
        ClearSelection();
        return true;
    }

    /// <summary>Sélectionne le texte entre deux positions de l'émulateur (essais).</summary>
    internal void Select(TerminalPosition start, TerminalPosition end)
    {
        _view.Selection = (new CellPosition(Emulator.DroppedLineCount + start.Line, start.Column),
            new CellPosition(Emulator.DroppedLineCount + end.Line, end.Column));
        _view.InvalidateVisual();
    }

    public void ClearSelection()
    {
        _view.Selection = null;
        _view.InvalidateVisual();
    }

    public void ScrollToBottom() => ScrollTo(0);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if ((e.Property == FontFamilyProperty || e.Property == FontSizeProperty) && _view is not null)
        {
            _view.SetFont(FontFamily, FontSize);
            UpdateGridSize();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        e.Handled = HandleShortcut(key, modifiers) || SendKey(key, modifiers);
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (e.Text.Length > 0 && !e.Text.Any(char.IsControl))
        {
            Send(e.Text);
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var position = _view.HitTest(e.GetPosition(_view));
        if (e.ClickCount == 2)
        {
            SelectWord(position);
        }
        else
        {
            _anchor = position;
            _selecting = true;
            CaptureMouse();
            ClearSelection();
        }

        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_selecting && _anchor is { } anchor)
        {
            _view.Selection = (anchor, _view.HitTest(e.GetPosition(_view)));
            _view.InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_selecting)
        {
            _selecting = false;
            ReleaseMouseCapture();
        }
    }

    /// <summary>Clic droit : menu de la sélection s'il y en a un, sinon copie de la sélection, ou collage sans sélection.</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (SelectionMenu is { } menu && _view.Selection is not null)
        {
            menu.PlacementTarget = this;
            menu.IsOpen = true;
        }
        else if (!CopySelection())
        {
            PasteClipboard();
        }

        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(_view.ScrollOffset + (Math.Sign(e.Delta) * WheelLines));
        e.Handled = true;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _view.ShowFocusedCursor = true;
        _view.InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _view.ShowFocusedCursor = false;
        _view.InvalidateVisual();
    }

    /// <summary>Raccourcis du contrôle : copier, coller, défilement de l'historique.</summary>
    private bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        var shift = modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        switch (key)
        {
            case Key.C when modifiers == ModifierKeys.Control:
                return CopySelection();
            case Key.C when shift:
                CopySelection();
                return true;
            case Key.V when modifiers == ModifierKeys.Control || shift:
                return PasteClipboard();
            case Key.Enter when shift:
                return RequestRunSelection();
            case Key.PageUp when modifiers == ModifierKeys.Shift:
                ScrollTo(_view.ScrollOffset + Emulator.Rows);
                return true;
            case Key.PageDown when modifiers == ModifierKeys.Shift:
                ScrollTo(_view.ScrollOffset - Emulator.Rows);
                return true;
            default:
                return false;
        }
    }

    private bool SendKey(Key key, ModifierKeys modifiers)
    {
        var sequence = KeyEncoder.Encode(key, modifiers, Emulator.ApplicationCursorKeys);
        if (sequence is null)
        {
            return false;
        }

        ClearSelection();
        Send(sequence);
        return true;
    }

    /// <summary>Colle le texte du presse-papiers ; retourne false s'il n'en contient pas.</summary>
    private bool PasteClipboard()
    {
        string? text = null;
        TryClipboard(() => text = Clipboard.ContainsText() ? Clipboard.GetText() : null);
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        Paste(text);
        return true;
    }

    /// <summary>Le presse-papiers peut être verrouillé par une autre application : l'opération est alors abandonnée.</summary>
    private static void TryClipboard(Action action)
    {
        try
        {
            action();
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
        }
    }

    private void Send(string text)
    {
        if (_connection is null)
        {
            return;
        }

        ScrollToBottom();
        _connection.Write(text);
    }

    private void SelectWord(CellPosition position)
    {
        lock (Emulator.SyncRoot)
        {
            var line = Emulator.GetLine(ToTerminalPosition(position).Line);
            bool IsWord(int column) => line[column].CodePoint is var c && c != 0 && (c > 0xFFFF || !WordDelimiters.Contains((char)c));
            if (!IsWord(position.Column))
            {
                return;
            }

            var start = position.Column;
            var end = position.Column;
            while (start > 0 && IsWord(start - 1))
            {
                start--;
            }

            while (end < Emulator.Columns - 1 && IsWord(end + 1))
            {
                end++;
            }

            _view.Selection = (position with { Column = start }, position with { Column = end });
        }

        _view.InvalidateVisual();
    }

    private TerminalPosition ToTerminalPosition(CellPosition position)
        => new((int)Math.Clamp(position.Line - Emulator.DroppedLineCount, 0, Emulator.LineCount - 1), position.Column);

    private void ScrollTo(int offset)
    {
        var clamped = Math.Clamp(offset, 0, Emulator.ScrollbackCount);
        if (clamped != _view.ScrollOffset)
        {
            _view.ScrollOffset = clamped;
            Render();
        }
    }

    private void UpdateGridSize()
    {
        var (columns, rows) = _view.GridSize(_view.RenderSize);
        if (columns == Emulator.Columns && rows == Emulator.Rows)
        {
            return;
        }

        Emulator.Resize(columns, rows);
        _connection?.Resize(columns, rows);
        Render();
    }

    /// <summary>Sortie reçue sur le fil de lecture : l'émulateur la traite tout de suite, l'affichage est regroupé.</summary>
    private void OnOutputReceived(string text)
    {
        Emulator.Feed(text);
        if (Interlocked.Exchange(ref _renderPending, 1) == 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, RenderSoon);
        }
    }

    /// <summary>
    /// Redessine au plus <see cref="MinRenderInterval"/> près, et pas du tout tant que le terminal n'est pas affiché
    /// (le spinner de Claude Code écrit plusieurs fois par seconde, et chaque image redessine toute la fenêtre).
    /// </summary>
    private void RenderSoon()
    {
        _renderTimer.Stop();
        if (!IsVisible)
        {
            return;
        }

        var wait = MinRenderInterval - TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastRender);
        if (wait > TimeSpan.Zero)
        {
            _renderTimer.Interval = wait;
            _renderTimer.Start();
            return;
        }

        Render();
    }

    /// <summary>Met à jour la barre de défilement et redessine ; l'historique consulté reste en place quand des lignes arrivent.</summary>
    private void Render()
    {
        _renderTimer.Stop();
        _lastRender = Environment.TickCount64;
        Interlocked.Exchange(ref _renderPending, 0);
        lock (Emulator.SyncRoot)
        {
            var scrollback = Emulator.ScrollbackCount;
            var total = Emulator.DroppedLineCount + scrollback;
            if (_view.ScrollOffset > 0)
            {
                _view.ScrollOffset = (int)Math.Clamp(_view.ScrollOffset + (total - _lastTotalLines), 0, scrollback);
            }

            _lastTotalLines = total;
            _scrollBar.Maximum = scrollback;
            _scrollBar.ViewportSize = Emulator.Rows;
            _scrollBar.LargeChange = Emulator.Rows;
            _scrollBar.Value = scrollback - _view.ScrollOffset;
        }

        _view.InvalidateVisual();
    }
}
