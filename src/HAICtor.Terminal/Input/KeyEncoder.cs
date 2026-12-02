using System.Windows.Input;

namespace HAICtor.Terminal.Input;

/// <summary>
/// Traduit une touche en séquence envoyée au programme (conventions xterm).
/// Les caractères imprimables ne sont pas traités ici : ils arrivent par la saisie de texte (TextInput), ce qui gère AltGr et les touches mortes.
/// </summary>
public static class KeyEncoder
{
    /// <summary>Séquence de la touche, ou null si la touche produit du texte ou n'a pas de séquence.</summary>
    public static string? Encode(Key key, ModifierKeys modifiers, bool applicationCursorKeys)
    {
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        var alt = (modifiers & ModifierKeys.Alt) != 0;
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        var modifier = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);

        switch (key)
        {
            case Key.Enter:
                return shift || alt ? "\e\r" : "\r";
            case Key.Back:
                return ctrl ? "\b" : alt ? "\e\x7f" : "\x7f";
            case Key.Tab:
                return shift ? "\e[Z" : ctrl ? null : "\t";
            case Key.Escape:
                return "\e";
            case Key.Up:
                return Cursor('A', modifier, applicationCursorKeys);
            case Key.Down:
                return Cursor('B', modifier, applicationCursorKeys);
            case Key.Right:
                return Cursor('C', modifier, applicationCursorKeys);
            case Key.Left:
                return Cursor('D', modifier, applicationCursorKeys);
            case Key.Home:
                return Cursor('H', modifier, applicationCursorKeys);
            case Key.End:
                return Cursor('F', modifier, applicationCursorKeys);
            case Key.Insert:
                return Tilde(2, modifier);
            case Key.Delete:
                return Tilde(3, modifier);
            case Key.PageUp:
                return Tilde(5, modifier);
            case Key.PageDown:
                return Tilde(6, modifier);
            case >= Key.F1 and <= Key.F4:
                var final = (char)('P' + (key - Key.F1));
                return modifier == 1 ? $"\eO{final}" : $"\e[1;{modifier}{final}";
            case >= Key.F5 and <= Key.F12:
                int[] codes = [15, 17, 18, 19, 20, 21, 23, 24];
                return Tilde(codes[key - Key.F5], modifier);
            case Key.Space when ctrl && !alt:
                return "\0";
        }

        // Ctrl+Alt correspond à AltGr : le caractère arrive par la saisie de texte.
        if (ctrl == alt)
        {
            return null;
        }

        var letter = key is >= Key.A and <= Key.Z ? (char)('a' + (key - Key.A)) : '\0';
        if (letter != '\0')
        {
            return ctrl ? ((char)(letter - 'a' + 1)).ToString() : shift ? $"\e{char.ToUpperInvariant(letter)}" : $"\e{letter}";
        }

        if (ctrl)
        {
            return key switch
            {
                Key.OemOpenBrackets => "\e",
                Key.Oem5 => "\x1c",
                Key.Oem6 => "\x1d",
                _ => null,
            };
        }

        return null;
    }

    private static string Cursor(char final, int modifier, bool applicationCursorKeys)
        => modifier != 1 ? $"\e[1;{modifier}{final}" : applicationCursorKeys ? $"\eO{final}" : $"\e[{final}";

    private static string Tilde(int code, int modifier)
        => modifier == 1 ? $"\e[{code}~" : $"\e[{code};{modifier}~";
}
