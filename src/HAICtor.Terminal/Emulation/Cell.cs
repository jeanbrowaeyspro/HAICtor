namespace HAICtor.Terminal.Emulation;

/// <summary>Couleur d'une cellule : couleur par défaut du thème, index de palette (0 à 255) ou RVB.</summary>
public readonly record struct TerminalColor(uint Value)
{
    private const uint IndexedFlag = 0x0100_0000;
    private const uint RgbFlag = 0x0200_0000;

    public static TerminalColor Default => default;

    public bool IsDefault => Value == 0;

    public bool IsIndexed => (Value & IndexedFlag) != 0;

    public bool IsRgb => (Value & RgbFlag) != 0;

    public int Index => (int)(Value & 0xFF);

    public byte R => (byte)(Value >> 16);

    public byte G => (byte)(Value >> 8);

    public byte B => (byte)Value;

    public static TerminalColor FromIndex(int index) => new(IndexedFlag | (uint)(index & 0xFF));

    public static TerminalColor FromRgb(int r, int g, int b)
        => new(RgbFlag | ((uint)(r & 0xFF) << 16) | ((uint)(g & 0xFF) << 8) | (uint)(b & 0xFF));
}

/// <summary>Attributs de rendu d'une cellule.</summary>
[Flags]
public enum CellFlags : ushort
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Inverse = 1 << 4,
    Hidden = 1 << 5,
    Strikethrough = 1 << 6,

    /// <summary>Première moitié d'un caractère double largeur.</summary>
    Wide = 1 << 7,

    /// <summary>Seconde moitié d'un caractère double largeur, sans texte propre.</summary>
    WideContinuation = 1 << 8,
}

/// <summary>Style courant d'écriture (le "stylo") : couleurs et attributs appliqués aux caractères imprimés.</summary>
public record struct CellStyle(TerminalColor Foreground, TerminalColor Background, CellFlags Flags);

/// <summary>Une cellule de la grille : un caractère (point de code Unicode, 0 = vide) et son style.</summary>
public record struct Cell(int CodePoint, TerminalColor Foreground, TerminalColor Background, CellFlags Flags)
{
    public CellStyle Style => new(Foreground, Background, Flags & ~(CellFlags.Wide | CellFlags.WideContinuation));

    public static Cell Blank(TerminalColor background) => new(0, TerminalColor.Default, background, CellFlags.None);

    public static Cell FromStyle(int codePoint, CellStyle style, CellFlags extra = CellFlags.None)
        => new(codePoint, style.Foreground, style.Background, style.Flags | extra);

    /// <summary>Cellule sans caractère ni fond particulier, supprimable en fin de ligne.</summary>
    public bool IsEmpty => CodePoint is 0 or ' ' && Background.IsDefault && (Flags & (CellFlags.Inverse | CellFlags.Underline | CellFlags.Strikethrough)) == 0;
}
