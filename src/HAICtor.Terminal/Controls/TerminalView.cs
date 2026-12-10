using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HAICtor.Terminal.Emulation;

namespace HAICtor.Terminal.Controls;

/// <summary>Position absolue d'une cellule : ligne numérotée depuis le début de la session (stable malgré l'historique limité).</summary>
internal readonly record struct CellPosition(long Line, int Column) : IComparable<CellPosition>
{
    public int CompareTo(CellPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
}

/// <summary>Surface de dessin de la grille : texte en GlyphRun, fonds, attributs, sélection et curseur.</summary>
internal sealed class TerminalView : FrameworkElement
{
    private const string FallbackFont = "Courier New";
    private const int MaxCachedBrushes = 512;

    private readonly Dictionary<Color, SolidColorBrush> _brushes = [];
    private readonly GlyphTypeface?[] _faces = new GlyphTypeface?[4];
    private Typeface[] _typefaces = [];

    public TerminalView()
    {
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    public required TerminalEmulator Emulator { get; init; }

    public TerminalPalette Palette { get; set; } = TerminalPalette.Dark;

    /// <summary>Nombre de lignes remontées dans l'historique (0 : bas de l'écran).</summary>
    public int ScrollOffset { get; set; }

    public (CellPosition Start, CellPosition End)? Selection { get; set; }

    public bool ShowFocusedCursor { get; set; }

    public double CellWidth { get; private set; } = 8;

    public double CellHeight { get; private set; } = 16;

    private double FontSize { get; set; } = 14;

    private double Baseline { get; set; } = 12;

    /// <summary>Charge la police : premier nom de la liste installé, sinon Courier New ; variantes grasse et italique.</summary>
    public void SetFont(FontFamily family, double size)
    {
        FontSize = size;
        var names = family.Source.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Append(FallbackFont);
        var chosen = names.Select(name => new FontFamily(name))
            .First(f => new Typeface(f, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out _) || f.Source == FallbackFont);
        _typefaces =
        [
            new Typeface(chosen, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            new Typeface(chosen, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            new Typeface(chosen, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal),
            new Typeface(chosen, FontStyles.Italic, FontWeights.Bold, FontStretches.Normal),
        ];
        for (var i = 0; i < _faces.Length; i++)
        {
            _faces[i] = _typefaces[i].TryGetGlyphTypeface(out var face) ? face : null;
        }

        var regular = _faces[0];
        if (regular is not null && regular.CharacterToGlyphMap.TryGetValue('M', out var glyph))
        {
            CellWidth = regular.AdvanceWidths[glyph] * size;
            CellHeight = Math.Ceiling(regular.Height * size);
            Baseline = Math.Round(regular.Baseline * size);
        }
        else
        {
            CellWidth = size * 0.6;
            CellHeight = Math.Ceiling(size * 1.2);
            Baseline = Math.Round(size);
        }

        InvalidateVisual();
    }

    /// <summary>Nombre de colonnes et de lignes qui tiennent dans la taille donnée.</summary>
    public (int Columns, int Rows) GridSize(Size size)
        => (Math.Max(1, (int)(size.Width / CellWidth)), Math.Max(1, (int)(size.Height / CellHeight)));

    /// <summary>Index (pour <see cref="TerminalEmulator.GetLine"/>) de la première ligne affichée, dans l'historique actuel. À appeler sous verrou.</summary>
    public int TopLineIndex => Emulator.LineCount - Emulator.Rows - Math.Min(ScrollOffset, Emulator.ScrollbackCount);

    /// <summary>Cellule sous un point de la vue, bornée à la grille.</summary>
    public CellPosition HitTest(Point point)
    {
        lock (Emulator.SyncRoot)
        {
            var row = Math.Clamp((int)(point.Y / CellHeight), 0, Emulator.Rows - 1);
            var column = Math.Clamp((int)(point.X / CellWidth), 0, Emulator.Columns - 1);
            return new CellPosition(Emulator.DroppedLineCount + TopLineIndex + row, column);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var palette = Palette;
        dc.DrawRectangle(Brush(palette.Background), null, new Rect(RenderSize));
        var pixelsPerDip = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
        lock (Emulator.SyncRoot)
        {
            var top = TopLineIndex;
            var columns = Emulator.Columns;
            for (var row = 0; row < Emulator.Rows; row++)
            {
                var line = Emulator.GetLine(top + row);
                var y = row * CellHeight;
                DrawLine(dc, line, columns, y, pixelsPerDip);
                DrawSelection(dc, Emulator.DroppedLineCount + top + row, columns, y);
            }

            var cursorRow = Emulator.CursorRow + ScrollOffset;
            if (Emulator.CursorVisible && cursorRow < Emulator.Rows)
            {
                var rect = new Rect(Emulator.CursorColumn * CellWidth, cursorRow * CellHeight, CellWidth, CellHeight);
                if (ShowFocusedCursor)
                {
                    dc.PushOpacity(0.7);
                    dc.DrawRectangle(Brush(palette.Cursor), null, rect);
                    dc.Pop();
                }
                else
                {
                    rect.Inflate(-0.5, -0.5);
                    dc.DrawRectangle(null, new Pen(Brush(palette.Cursor), 1), rect);
                }
            }
        }
    }

    /// <summary>Dessine une ligne par plages de cellules de même style.</summary>
    private void DrawLine(DrawingContext dc, TerminalLine line, int columns, double y, float pixelsPerDip)
    {
        var start = 0;
        while (start < columns)
        {
            var style = line[start].Style;
            var end = start + 1;
            while (end < columns && line[end].Style == style)
            {
                end++;
            }

            DrawRun(dc, line, start, end, style, y, pixelsPerDip);
            start = end;
        }
    }

    private void DrawRun(DrawingContext dc, TerminalLine line, int start, int end, CellStyle style, double y, float pixelsPerDip)
    {
        var palette = Palette;
        var foreground = palette.Resolve(style.Foreground, palette.Foreground);
        var background = palette.Resolve(style.Background, palette.Background);
        if ((style.Flags & CellFlags.Inverse) != 0)
        {
            (foreground, background) = (background, foreground);
        }

        if ((style.Flags & CellFlags.Dim) != 0)
        {
            foreground.A /= 2;
        }

        if ((style.Flags & CellFlags.Hidden) != 0)
        {
            foreground = background;
        }

        var x = start * CellWidth;
        var width = (end - start) * CellWidth;
        if (background != palette.Background)
        {
            dc.DrawRectangle(Brush(background), null, new Rect(x, y, width, CellHeight));
        }

        var brush = Brush(foreground);
        DrawText(dc, line, start, end, style.Flags, brush, y, pixelsPerDip);
        if ((style.Flags & CellFlags.Underline) != 0)
        {
            dc.DrawRectangle(brush, null, new Rect(x, y + Baseline + 1, width, 1));
        }

        if ((style.Flags & CellFlags.Strikethrough) != 0)
        {
            dc.DrawRectangle(brush, null, new Rect(x, y + Math.Round(CellHeight / 2), width, 1));
        }
    }

    /// <summary>Texte d'une plage : GlyphRun pour les glyphes de la police, FormattedText (police de substitution) pour les autres.</summary>
    private void DrawText(DrawingContext dc, TerminalLine line, int start, int end, CellFlags flags, Brush brush, double y, float pixelsPerDip)
    {
        var faceIndex = ((flags & CellFlags.Bold) != 0 ? 1 : 0) + ((flags & CellFlags.Italic) != 0 ? 2 : 0);
        var face = _faces[faceIndex] ?? _faces[0];
        var glyphs = new List<ushort>();
        var advances = new List<double>();
        var runStart = start;

        void Flush(int column)
        {
            if (glyphs.Count > 0 && face is not null)
            {
                var origin = new Point(runStart * CellWidth, y + Baseline);
                dc.DrawGlyphRun(brush, new GlyphRun(face, 0, false, FontSize, pixelsPerDip, glyphs.ToArray(), origin, advances.ToArray(), null, null, null, null, null, null));
            }

            glyphs.Clear();
            advances.Clear();
            runStart = column;
        }

        for (var column = start; column < end; column++)
        {
            var cell = line[column];
            if ((cell.Flags & CellFlags.WideContinuation) != 0)
            {
                continue;
            }

            var cells = (cell.Flags & CellFlags.Wide) != 0 ? 2 : 1;
            var codePoint = cell.CodePoint == 0 ? ' ' : cell.CodePoint;
            if (face is not null && face.CharacterToGlyphMap.TryGetValue(codePoint, out var glyph))
            {
                if (glyphs.Count == 0)
                {
                    runStart = column;
                }

                glyphs.Add(glyph);
                advances.Add(cells * CellWidth);
                continue;
            }

            Flush(column + cells);
            var text = new FormattedText(char.ConvertFromUtf32(codePoint), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typefaces[faceIndex], FontSize, brush, pixelsPerDip)
            {
                MaxTextWidth = cells * CellWidth + 1,
                MaxLineCount = 1,
            };
            dc.DrawText(text, new Point(column * CellWidth, y + Baseline - text.Baseline));
        }

        Flush(end);
    }

    private void DrawSelection(DrawingContext dc, long absoluteLine, int columns, double y)
    {
        if (Selection is not { } selection)
        {
            return;
        }

        var (start, end) = selection.Start.CompareTo(selection.End) <= 0 ? selection : (selection.End, selection.Start);
        if (absoluteLine < start.Line || absoluteLine > end.Line)
        {
            return;
        }

        var from = absoluteLine == start.Line ? start.Column : 0;
        var to = absoluteLine == end.Line ? end.Column + 1 : columns;
        dc.DrawRectangle(Brush(Palette.Selection), null, new Rect(from * CellWidth, y, Math.Max(0, to - from) * CellWidth, CellHeight));
    }

    /// <summary>Pinceau figé, mis en cache (les mêmes couleurs reviennent à chaque image).</summary>
    private SolidColorBrush Brush(Color color)
    {
        if (!_brushes.TryGetValue(color, out var brush))
        {
            if (_brushes.Count >= MaxCachedBrushes)
            {
                _brushes.Clear();
            }

            brush = new SolidColorBrush(color);
            brush.Freeze();
            _brushes[color] = brush;
        }

        return brush;
    }
}
