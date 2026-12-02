using System.Text;

namespace HAICtor.Terminal.Emulation;

/// <summary>Position dans le terminal : ligne (historique puis écran, voir <see cref="TerminalEmulator.GetLine"/>) et colonne.</summary>
public readonly record struct TerminalPosition(int Line, int Column) : IComparable<TerminalPosition>
{
    public int CompareTo(TerminalPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
}

/// <summary>
/// Émulateur de terminal VT (sous-ensemble xterm utilisé par la pseudo-console Windows) : grille de cellules,
/// historique, écran alternatif, couleurs 16 / 256 / RVB, région de défilement.
/// Thread-safe : <see cref="Feed"/> verrouille <see cref="SyncRoot"/>, que le rendu doit aussi verrouiller pour lire la grille.
/// </summary>
public sealed class TerminalEmulator : IVtHandler
{
    public const int DefaultScrollbackLines = 2000;

    private static readonly int[] DecSpecialGraphics =
    [
        0x00A0, 0x25C6, 0x2592, 0x2409, 0x240C, 0x240D, 0x240A, 0x00B0, 0x00B1, 0x2424, 0x240B, 0x2518, 0x2510, 0x250C,
        0x2514, 0x253C, 0x23BA, 0x23BB, 0x2500, 0x23BC, 0x23BD, 0x251C, 0x2524, 0x2534, 0x252C, 0x2502, 0x2264, 0x2265,
        0x03C0, 0x2260, 0x00A3, 0x00B7,
    ];

    private readonly VtParser _parser;
    private readonly ScrollbackBuffer _scrollback;
    private readonly Screen _main;
    private readonly Screen _alternate;
    private readonly List<Action> _notifications = [];
    private Screen _screen;
    private CellStyle _style;
    private int _x;
    private int _y;
    private bool _wrapPending;
    private int _top;
    private int _bottom;
    private bool _originMode;
    private bool _autoWrap = true;
    private bool _insertMode;
    private bool _lineDrawing;
    private int _lastPrinted = ' ';

    public TerminalEmulator(int columns = 80, int rows = 24, int scrollbackLines = DefaultScrollbackLines)
    {
        Columns = Math.Max(1, columns);
        Rows = Math.Max(1, rows);
        _parser = new VtParser(this);
        _scrollback = new ScrollbackBuffer(scrollbackLines);
        _main = new Screen(Columns, Rows);
        _alternate = new Screen(Columns, Rows);
        _screen = _main;
        _bottom = Rows - 1;
    }

    /// <summary>Verrou à prendre pour lire la grille pendant que la sortie arrive.</summary>
    public object SyncRoot { get; } = new();

    public int Columns { get; private set; }

    public int Rows { get; private set; }

    public int CursorColumn => _x;

    public int CursorRow => _y;

    public bool CursorVisible { get; private set; } = true;

    /// <summary>Touches fléchées en mode application (DECCKM).</summary>
    public bool ApplicationCursorKeys { get; private set; }

    /// <summary>Le programme accepte le collage encadré (mode 2004).</summary>
    public bool BracketedPaste { get; private set; }

    public bool IsAlternateScreen => _screen == _alternate;

    public string Title { get; private set; } = string.Empty;

    /// <summary>Lignes d'historique accessibles (aucune sur l'écran alternatif).</summary>
    public int ScrollbackCount => IsAlternateScreen ? 0 : _scrollback.Count;

    /// <summary>Lignes d'historique oubliées depuis le début : <c>DroppedLineCount + index</c> est un numéro de ligne stable.</summary>
    public long DroppedLineCount => _scrollback.DroppedCount;

    /// <summary>Nombre total de lignes : historique puis écran.</summary>
    public int LineCount => ScrollbackCount + Rows;

    /// <summary>Réponses du terminal à renvoyer au programme (position du curseur, attributs).</summary>
    public event Action<string>? Response;

    public event Action? TitleChanged;

    /// <summary>Le programme a activé ou désactivé le collage encadré (<see cref="BracketedPaste"/>), sur le fil de lecture.</summary>
    public event Action? BracketedPasteChanged;

    public event Action? Bell;

    /// <summary>Ligne d'index donné : de 0 à <see cref="ScrollbackCount"/> - 1 l'historique, ensuite l'écran.</summary>
    public TerminalLine GetLine(int index)
        => index < ScrollbackCount ? _scrollback[index] : _screen.Lines[index - ScrollbackCount];

    /// <summary>
    /// Traite la sortie du programme. Les événements sont levés après le verrou, dans l'ordre : un abonné qui écrit
    /// dans le tuyau du programme ou attend le fil de l'interface ne bloque pas le rendu.
    /// </summary>
    public void Feed(string text)
    {
        Action[] notifications;
        lock (SyncRoot)
        {
            _parser.Feed(text);
            if (_notifications.Count == 0)
            {
                return;
            }

            notifications = [.. _notifications];
            _notifications.Clear();
        }

        foreach (var notify in notifications)
        {
            notify();
        }
    }

    /// <summary>Événement à lever à la fin de <see cref="Feed"/>, hors du verrou.</summary>
    private void Notify(Action notify) => _notifications.Add(notify);

    private void Respond(string text) => Notify(() => Response?.Invoke(text));

    /// <summary>Change la taille de la grille, sans réagencer les lignes (la pseudo-console redessine l'écran).</summary>
    public void Resize(int columns, int rows)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        lock (SyncRoot)
        {
            if (columns == Columns && rows == Rows)
            {
                return;
            }

            var removed = ResizeScreen(_main, columns, rows, _screen == _main ? _y : 0, true);
            ResizeScreen(_alternate, columns, rows, _screen == _alternate ? _y : 0, false);
            Columns = columns;
            Rows = rows;
            _top = 0;
            _bottom = rows - 1;
            _y = Math.Clamp(_y - (_screen == _main ? removed : 0), 0, rows - 1);
            _x = Math.Min(_x, columns - 1);
            _wrapPending = false;
        }
    }

    /// <summary>Texte compris entre deux positions incluses, lignes jointes comme à l'écran.</summary>
    public string GetText(TerminalPosition start, TerminalPosition end)
    {
        if (end.CompareTo(start) < 0)
        {
            (start, end) = (end, start);
        }

        var builder = new StringBuilder();
        lock (SyncRoot)
        {
            var last = Math.Min(end.Line, LineCount - 1);
            for (var index = Math.Max(0, start.Line); index <= last; index++)
            {
                var line = GetLine(index);
                var from = index == start.Line ? start.Column : 0;
                var to = index == end.Line ? Math.Min(end.Column + 1, Columns) : Columns;
                var lineStart = builder.Length;
                line.AppendText(builder, from, to);
                if (index == last || !line.IsWrapped)
                {
                    var length = builder.Length;
                    while (length > lineStart && builder[length - 1] == ' ')
                    {
                        length--;
                    }

                    builder.Length = length;
                    if (index != last)
                    {
                        builder.AppendLine();
                    }
                }
            }
        }

        return builder.ToString();
    }

    private TerminalLine CurrentLine => _screen.Lines[_y];

    private Cell BlankCell => Cell.Blank(_style.Background);

    void IVtHandler.Print(int codePoint) => Print(codePoint);

    private void Print(int codePoint)
    {
        if (_lineDrawing && codePoint is >= 0x5F and <= 0x7E)
        {
            codePoint = DecSpecialGraphics[codePoint - 0x5F];
        }

        var width = CharWidth.Of(codePoint);
        if (width == 0 || width > Columns)
        {
            return;
        }

        if (_wrapPending && _autoWrap)
        {
            WrapToNextLine();
        }

        _wrapPending = false;
        if (width == 2 && _x == Columns - 1)
        {
            if (!_autoWrap)
            {
                return;
            }

            CurrentLine[_x] = BlankCell;
            WrapToNextLine();
        }

        var line = CurrentLine;
        if (_insertMode)
        {
            InsertCells(width);
        }

        ClearWideCharAt(line, _x);
        ClearWideCharAt(line, _x + width - 1);
        line[_x] = Cell.FromStyle(codePoint, _style, width == 2 ? CellFlags.Wide : CellFlags.None);
        if (width == 2)
        {
            line[_x + 1] = Cell.FromStyle(0, _style, CellFlags.WideContinuation);
        }

        _lastPrinted = codePoint;
        _x += width;
        if (_x >= Columns)
        {
            _x = Columns - 1;
            _wrapPending = true;
        }
    }

    private void WrapToNextLine()
    {
        CurrentLine.IsWrapped = true;
        _x = 0;
        LineFeed();
    }

    /// <summary>Efface les deux moitiés d'un caractère double dont une moitié va être écrasée.</summary>
    private void ClearWideCharAt(TerminalLine line, int column)
    {
        var cell = line[column];
        if ((cell.Flags & CellFlags.WideContinuation) != 0 && column > 0)
        {
            line[column - 1] = BlankCell;
            line[column] = BlankCell;
        }
        else if ((cell.Flags & CellFlags.Wide) != 0 && column + 1 < Columns)
        {
            line[column] = BlankCell;
            line[column + 1] = BlankCell;
        }
    }

    void IVtHandler.Execute(char control)
    {
        switch (control)
        {
            case '\a':
                Notify(() => Bell?.Invoke());
                break;
            case '\b':
                _x = Math.Max(0, _x - 1);
                _wrapPending = false;
                break;
            case '\t':
                _x = Math.Min(Columns - 1, ((_x / 8) + 1) * 8);
                break;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                break;
            case '\r':
                _x = 0;
                _wrapPending = false;
                break;
        }
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (_y == _bottom)
        {
            ScrollUp(1, _top, _bottom);
        }
        else if (_y < Rows - 1)
        {
            _y++;
        }
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (_y == _top)
        {
            ScrollDown(1, _top, _bottom);
        }
        else if (_y > 0)
        {
            _y--;
        }
    }

    /// <summary>Fait monter les lignes [top, bottom] ; les lignes sorties en haut de l'écran principal vont dans l'historique.</summary>
    private void ScrollUp(int count, int top, int bottom)
    {
        var lines = _screen.Lines;
        count = Math.Min(count, bottom - top + 1);
        var toScrollback = top == 0 && _screen == _main;
        for (var i = 0; i < count; i++)
        {
            var removed = lines[top];
            if (toScrollback)
            {
                _scrollback.Add(removed.CloneTrimmed());
            }

            Array.Copy(lines, top + 1, lines, top, bottom - top);
            removed.Reset(BlankCell);
            lines[bottom] = removed;
        }
    }

    private void ScrollDown(int count, int top, int bottom)
    {
        var lines = _screen.Lines;
        count = Math.Min(count, bottom - top + 1);
        for (var i = 0; i < count; i++)
        {
            var removed = lines[bottom];
            Array.Copy(lines, top, lines, top + 1, bottom - top);
            removed.Reset(BlankCell);
            lines[top] = removed;
        }
    }

    void IVtHandler.EscDispatch(char final, char intermediate)
    {
        if (intermediate == '(')
        {
            _lineDrawing = final == '0';
            return;
        }

        if (intermediate != '\0')
        {
            return;
        }

        switch (final)
        {
            case '7':
                SaveCursor();
                break;
            case '8':
                RestoreCursor();
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                _x = 0;
                LineFeed();
                break;
            case 'M':
                ReverseIndex();
                break;
            case 'c':
                Reset();
                break;
        }
    }

    void IVtHandler.OscDispatch(string data)
    {
        var separator = data.IndexOf(';');
        if (separator > 0 && data[..separator] is "0" or "2")
        {
            Title = data[(separator + 1)..];
            Notify(() => TitleChanged?.Invoke());
        }
    }

    void IVtHandler.CsiDispatch(char final, char privateMarker, char intermediate, VtParams p)
    {
        if (privateMarker == '?')
        {
            if (final is 'h' or 'l')
            {
                SetPrivateModes(p, final == 'h');
            }

            return;
        }

        if (intermediate != '\0')
        {
            return;
        }

        if (privateMarker == '>')
        {
            if (final == 'c')
            {
                Respond("\e[>0;10;1c");
            }

            return;
        }

        if (privateMarker != '\0')
        {
            return;
        }

        switch (final)
        {
            case '@':
                InsertCells(p.GetCount(0));
                break;
            case 'A':
                MoveCursor(_x, Math.Max(_y - p.GetCount(0), _y >= _top ? _top : 0));
                break;
            case 'B':
            case 'e':
                MoveCursor(_x, Math.Min(_y + p.GetCount(0), _y <= _bottom ? _bottom : Rows - 1));
                break;
            case 'C':
            case 'a':
                MoveCursor(_x + p.GetCount(0), _y);
                break;
            case 'D':
                MoveCursor(_x - p.GetCount(0), _y);
                break;
            case 'E':
                MoveCursor(0, Math.Min(_y + p.GetCount(0), _y <= _bottom ? _bottom : Rows - 1));
                break;
            case 'F':
                MoveCursor(0, Math.Max(_y - p.GetCount(0), _y >= _top ? _top : 0));
                break;
            case 'G':
            case '`':
                MoveCursor(p.GetCount(0) - 1, _y);
                break;
            case 'H':
            case 'f':
                SetCursorPosition(p.GetCount(0) - 1, p.GetCount(1) - 1);
                break;
            case 'I':
                for (var i = 0; i < p.GetCount(0); i++)
                {
                    ((IVtHandler)this).Execute('\t');
                }

                break;
            case 'J':
                EraseDisplay(p.Get(0, 0));
                break;
            case 'K':
                EraseLine(p.Get(0, 0));
                break;
            case 'L':
                if (_y >= _top && _y <= _bottom)
                {
                    ScrollDown(p.GetCount(0), _y, _bottom);
                    _x = 0;
                }

                break;
            case 'M':
                if (_y >= _top && _y <= _bottom)
                {
                    DeleteLines(p.GetCount(0));
                }

                break;
            case 'P':
                DeleteCells(p.GetCount(0));
                break;
            case 'S':
                ScrollUp(p.GetCount(0), _top, _bottom);
                break;
            case 'T':
                ScrollDown(p.GetCount(0), _top, _bottom);
                break;
            case 'X':
                ClearWideCharAt(CurrentLine, _x);
                CurrentLine.Fill(_x, _x + p.GetCount(0), BlankCell);
                _wrapPending = false;
                break;
            case 'Z':
                MoveCursor(Math.Max(0, ((_x - 1) / 8) * 8), _y);
                break;
            case 'b':
                for (var i = 0; i < p.GetCount(0); i++)
                {
                    Print(_lastPrinted);
                }

                break;
            case 'c':
                Respond("\e[?1;2c");
                break;
            case 'd':
                SetCursorPosition(p.GetCount(0) - 1, _x);
                break;
            case 'h':
            case 'l':
                if (p.Get(0, 0) == 4)
                {
                    _insertMode = final == 'h';
                }

                break;
            case 'm':
                SelectGraphicRendition(p);
                break;
            case 'n':
                ReportStatus(p.Get(0, 0));
                break;
            case 'r':
                SetScrollRegion(p.GetCount(0) - 1, p.Get(1, Rows) - 1);
                break;
            case 's':
                SaveCursor();
                break;
            case 'u':
                RestoreCursor();
                break;
        }
    }

    private void MoveCursor(int x, int y)
    {
        _x = Math.Clamp(x, 0, Columns - 1);
        _y = Math.Clamp(y, 0, Rows - 1);
        _wrapPending = false;
    }

    private void SetCursorPosition(int row, int column)
    {
        if (_originMode)
        {
            MoveCursor(column, Math.Clamp(row + _top, _top, _bottom));
        }
        else
        {
            MoveCursor(column, row);
        }
    }

    private void SetScrollRegion(int top, int bottom)
    {
        bottom = Math.Min(bottom, Rows - 1);
        if (top < 0 || top >= bottom)
        {
            return;
        }

        _top = top;
        _bottom = bottom;
        SetCursorPosition(0, 0);
    }

    private void EraseDisplay(int mode)
    {
        var lines = _screen.Lines;
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (var row = _y + 1; row < Rows; row++)
                {
                    lines[row].Reset(BlankCell);
                }

                break;
            case 1:
                EraseLine(1);
                for (var row = 0; row < _y; row++)
                {
                    lines[row].Reset(BlankCell);
                }

                break;
            case 2:
                foreach (var line in lines)
                {
                    line.Reset(BlankCell);
                }

                break;
            case 3:
                _scrollback.Clear();
                break;
        }
    }

    private void EraseLine(int mode)
    {
        var line = CurrentLine;
        switch (mode)
        {
            case 0:
                ClearWideCharAt(line, _x);
                line.Fill(_x, Columns, BlankCell);
                line.IsWrapped = false;
                break;
            case 1:
                ClearWideCharAt(line, _x);
                line.Fill(0, _x + 1, BlankCell);
                break;
            case 2:
                line.Reset(BlankCell);
                break;
        }

        _wrapPending = false;
    }

    private void InsertCells(int count)
    {
        var cells = CurrentLine.Cells;
        count = Math.Min(count, Columns - _x);
        cells[_x..(Columns - count)].CopyTo(cells[(_x + count)..]);
        cells.Slice(_x, count).Fill(BlankCell);
        _wrapPending = false;
    }

    private void DeleteCells(int count)
    {
        var cells = CurrentLine.Cells;
        count = Math.Min(count, Columns - _x);
        cells[(_x + count)..].CopyTo(cells[_x..]);
        cells[(Columns - count)..].Fill(BlankCell);
        _wrapPending = false;
    }

    private void DeleteLines(int count)
    {
        var lines = _screen.Lines;
        count = Math.Min(count, _bottom - _y + 1);
        for (var i = 0; i < count; i++)
        {
            var removed = lines[_y];
            Array.Copy(lines, _y + 1, lines, _y, _bottom - _y);
            removed.Reset(BlankCell);
            lines[_bottom] = removed;
        }

        _x = 0;
    }

    private void ReportStatus(int request)
    {
        switch (request)
        {
            case 5:
                Respond("\e[0n");
                break;
            case 6:
                Respond($"\e[{_y + 1};{_x + 1}R");
                break;
        }
    }

    private void SetPrivateModes(VtParams p, bool enable)
    {
        for (var i = 0; i < p.Count; i++)
        {
            switch (p.Get(i, 0))
            {
                case 1:
                    ApplicationCursorKeys = enable;
                    break;
                case 6:
                    _originMode = enable;
                    SetCursorPosition(0, 0);
                    break;
                case 7:
                    _autoWrap = enable;
                    break;
                case 25:
                    CursorVisible = enable;
                    break;
                case 47:
                case 1047:
                    SwitchScreen(enable, false);
                    break;
                case 1049:
                    SwitchScreen(enable, true);
                    break;
                case 2004:
                    SetBracketedPaste(enable);
                    break;
            }
        }
    }

    private void SetBracketedPaste(bool enable)
    {
        if (BracketedPaste != enable)
        {
            BracketedPaste = enable;
            Notify(() => BracketedPasteChanged?.Invoke());
        }
    }

    private void SwitchScreen(bool alternate, bool saveCursor)
    {
        if (alternate == IsAlternateScreen)
        {
            return;
        }

        if (alternate)
        {
            if (saveCursor)
            {
                SaveCursor();
            }

            _screen = _alternate;
            foreach (var line in _alternate.Lines)
            {
                line.Reset(BlankCell);
            }
        }
        else
        {
            _screen = _main;
            if (saveCursor)
            {
                RestoreCursor();
            }
        }

        _wrapPending = false;
    }

    private void SaveCursor() => _screen.Saved = new SavedCursor(_x, _y, _style, _originMode, _lineDrawing);

    private void RestoreCursor()
    {
        var saved = _screen.Saved ?? new SavedCursor(0, 0, default, false, false);
        _style = saved.Style;
        _originMode = saved.OriginMode;
        _lineDrawing = saved.LineDrawing;
        MoveCursor(saved.X, saved.Y);
    }

    private void Reset()
    {
        _screen = _main;
        _style = default;
        _top = 0;
        _bottom = Rows - 1;
        _originMode = false;
        _autoWrap = true;
        _insertMode = false;
        _lineDrawing = false;
        CursorVisible = true;
        ApplicationCursorKeys = false;
        SetBracketedPaste(false);
        _main.Saved = null;
        _alternate.Saved = null;
        _scrollback.Clear();
        foreach (var line in _main.Lines)
        {
            line.Reset(default);
        }

        MoveCursor(0, 0);
    }

    private void SelectGraphicRendition(VtParams p)
    {
        if (p.Count == 0)
        {
            _style = default;
            return;
        }

        for (var i = 0; i < p.Count; i++)
        {
            var code = p.Get(i, 0);
            switch (code)
            {
                case 0:
                    _style = default;
                    break;
                case 1:
                    _style.Flags |= CellFlags.Bold;
                    break;
                case 2:
                    _style.Flags |= CellFlags.Dim;
                    break;
                case 3:
                    _style.Flags |= CellFlags.Italic;
                    break;
                case 4:
                    var underline = !p.IsSub(i + 1) || p.Get(i + 1, 1) != 0;
                    SetFlag(CellFlags.Underline, underline);
                    while (p.IsSub(i + 1))
                    {
                        i++;
                    }

                    break;
                case 7:
                    _style.Flags |= CellFlags.Inverse;
                    break;
                case 8:
                    _style.Flags |= CellFlags.Hidden;
                    break;
                case 9:
                    _style.Flags |= CellFlags.Strikethrough;
                    break;
                case 21:
                    _style.Flags |= CellFlags.Underline;
                    break;
                case 22:
                    _style.Flags &= ~(CellFlags.Bold | CellFlags.Dim);
                    break;
                case 23:
                    _style.Flags &= ~CellFlags.Italic;
                    break;
                case 24:
                    _style.Flags &= ~CellFlags.Underline;
                    break;
                case 27:
                    _style.Flags &= ~CellFlags.Inverse;
                    break;
                case 28:
                    _style.Flags &= ~CellFlags.Hidden;
                    break;
                case 29:
                    _style.Flags &= ~CellFlags.Strikethrough;
                    break;
                case >= 30 and <= 37:
                    _style.Foreground = TerminalColor.FromIndex(code - 30);
                    break;
                case 38:
                    _style.Foreground = ReadExtendedColor(p, ref i) ?? _style.Foreground;
                    break;
                case 39:
                    _style.Foreground = TerminalColor.Default;
                    break;
                case >= 40 and <= 47:
                    _style.Background = TerminalColor.FromIndex(code - 40);
                    break;
                case 48:
                    _style.Background = ReadExtendedColor(p, ref i) ?? _style.Background;
                    break;
                case 49:
                    _style.Background = TerminalColor.Default;
                    break;
                case 58:
                    ReadExtendedColor(p, ref i);
                    break;
                case >= 90 and <= 97:
                    _style.Foreground = TerminalColor.FromIndex(code - 90 + 8);
                    break;
                case >= 100 and <= 107:
                    _style.Background = TerminalColor.FromIndex(code - 100 + 8);
                    break;
            }
        }
    }

    private void SetFlag(CellFlags flag, bool enable)
        => _style.Flags = enable ? _style.Flags | flag : _style.Flags & ~flag;

    /// <summary>Couleur 256 (5;n) ou RVB (2;r;g;b), séparée par ';' ou par ':' (avec espace colorimétrique facultatif).</summary>
    private static TerminalColor? ReadExtendedColor(VtParams p, ref int i)
    {
        if (p.IsSub(i + 1))
        {
            var kind = p.Get(i + 1, 0);
            var first = i + 2;
            var last = i + 1;
            while (p.IsSub(last + 1))
            {
                last++;
            }

            i = last;
            var count = last - first + 1;
            return kind switch
            {
                5 when count >= 1 => TerminalColor.FromIndex(p.Get(first, 0)),
                2 when count >= 3 => TerminalColor.FromRgb(p.Get(last - 2, 0), p.Get(last - 1, 0), p.Get(last, 0)),
                _ => null,
            };
        }

        switch (p.Get(i + 1, -1))
        {
            case 5:
                i += 2;
                return TerminalColor.FromIndex(p.Get(i, 0));
            case 2:
                i += 4;
                return TerminalColor.FromRgb(p.Get(i - 2, 0), p.Get(i - 1, 0), p.Get(i, 0));
            default:
                i += 1;
                return null;
        }
    }

    /// <summary>Redimensionne un écran ; retourne le nombre de lignes retirées en haut.</summary>
    private int ResizeScreen(Screen screen, int columns, int rows, int cursorRow, bool toScrollback)
    {
        foreach (var line in screen.Lines)
        {
            line.Resize(columns);
        }

        var lines = screen.Lines;
        var removedTop = Math.Clamp(cursorRow + 1 - rows, 0, Math.Max(0, lines.Length - rows));
        if (toScrollback)
        {
            for (var i = 0; i < removedTop; i++)
            {
                _scrollback.Add(lines[i].CloneTrimmed());
            }
        }

        var resized = new TerminalLine[rows];
        for (var row = 0; row < rows; row++)
        {
            var source = row + removedTop;
            resized[row] = source < lines.Length ? lines[source] : new TerminalLine(columns);
        }

        screen.Lines = resized;
        return removedTop;
    }

    private readonly record struct SavedCursor(int X, int Y, CellStyle Style, bool OriginMode, bool LineDrawing);

    private sealed class Screen(int columns, int rows)
    {
        public TerminalLine[] Lines { get; set; } = Enumerable.Range(0, rows).Select(_ => new TerminalLine(columns)).ToArray();

        public SavedCursor? Saved { get; set; }
    }
}
