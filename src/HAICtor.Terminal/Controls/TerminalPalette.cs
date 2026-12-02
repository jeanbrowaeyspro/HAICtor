using System.Windows.Media;
using HAICtor.Terminal.Emulation;

namespace HAICtor.Terminal.Controls;

/// <summary>Couleurs du terminal : texte et fond par défaut, curseur, sélection et 256 couleurs de palette.</summary>
public sealed class TerminalPalette
{
    private readonly Color[] _colors = new Color[256];

    /// <param name="ansi">Les 16 couleurs ANSI (8 normales puis 8 vives).</param>
    public TerminalPalette(Color foreground, Color background, Color cursor, Color selection, IReadOnlyList<Color> ansi)
    {
        if (ansi.Count != 16)
        {
            throw new ArgumentException("16 couleurs ANSI attendues.", nameof(ansi));
        }

        Foreground = foreground;
        Background = background;
        Cursor = cursor;
        Selection = selection;
        for (var i = 0; i < 16; i++)
        {
            _colors[i] = ansi[i];
        }

        byte[] levels = [0, 95, 135, 175, 215, 255];
        for (var i = 0; i < 216; i++)
        {
            _colors[16 + i] = Color.FromRgb(levels[i / 36], levels[(i / 6) % 6], levels[i % 6]);
        }

        for (var i = 0; i < 24; i++)
        {
            var level = (byte)(8 + (i * 10));
            _colors[232 + i] = Color.FromRgb(level, level, level);
        }
    }

    public Color Foreground { get; }

    public Color Background { get; }

    public Color Cursor { get; }

    public Color Selection { get; }

    public static TerminalPalette Dark { get; } = new(
        Color.FromRgb(0xCC, 0xCC, 0xCC),
        Color.FromRgb(0x0C, 0x0C, 0x0C),
        Color.FromRgb(0xFF, 0xFF, 0xFF),
        Color.FromArgb(0x80, 0x26, 0x4F, 0x78),
        [
            Color.FromRgb(0x0C, 0x0C, 0x0C), Color.FromRgb(0xC5, 0x0F, 0x1F), Color.FromRgb(0x13, 0xA1, 0x0E), Color.FromRgb(0xC1, 0x9C, 0x00),
            Color.FromRgb(0x00, 0x37, 0xDA), Color.FromRgb(0x88, 0x17, 0x98), Color.FromRgb(0x3A, 0x96, 0xDD), Color.FromRgb(0xCC, 0xCC, 0xCC),
            Color.FromRgb(0x76, 0x76, 0x76), Color.FromRgb(0xE7, 0x48, 0x56), Color.FromRgb(0x16, 0xC6, 0x0C), Color.FromRgb(0xF9, 0xF1, 0xA5),
            Color.FromRgb(0x3B, 0x78, 0xFF), Color.FromRgb(0xB4, 0x00, 0x9E), Color.FromRgb(0x61, 0xD6, 0xD6), Color.FromRgb(0xF2, 0xF2, 0xF2),
        ]);

    public static TerminalPalette Light { get; } = new(
        Color.FromRgb(0x1E, 0x1E, 0x1E),
        Color.FromRgb(0xFF, 0xFF, 0xFF),
        Color.FromRgb(0x1E, 0x1E, 0x1E),
        Color.FromArgb(0x80, 0xAD, 0xD6, 0xFF),
        [
            Color.FromRgb(0x00, 0x00, 0x00), Color.FromRgb(0xC5, 0x0F, 0x1F), Color.FromRgb(0x0E, 0x7A, 0x0D), Color.FromRgb(0x9A, 0x6E, 0x00),
            Color.FromRgb(0x00, 0x37, 0xDA), Color.FromRgb(0x88, 0x17, 0x98), Color.FromRgb(0x1A, 0x73, 0xB0), Color.FromRgb(0x76, 0x76, 0x76),
            Color.FromRgb(0x4D, 0x4D, 0x4D), Color.FromRgb(0xE7, 0x48, 0x56), Color.FromRgb(0x13, 0xA1, 0x0E), Color.FromRgb(0xB0, 0x8B, 0x00),
            Color.FromRgb(0x3B, 0x78, 0xFF), Color.FromRgb(0xB4, 0x00, 0x9E), Color.FromRgb(0x0F, 0x8C, 0x8C), Color.FromRgb(0x1E, 0x1E, 0x1E),
        ]);

    /// <summary>Couleur réelle d'une couleur de cellule ; <paramref name="fallback"/> pour la couleur par défaut.</summary>
    public Color Resolve(TerminalColor color, Color fallback)
    {
        if (color.IsRgb)
        {
            return Color.FromRgb(color.R, color.G, color.B);
        }

        return color.IsIndexed ? _colors[color.Index] : fallback;
    }
}
