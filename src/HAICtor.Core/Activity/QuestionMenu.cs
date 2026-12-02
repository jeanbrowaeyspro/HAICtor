using System.Text.RegularExpressions;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Core.Activity;

/// <summary>Ligne numérotée d'un menu de Claude Code : numéro, texte sans case, case cochée ou non (null : pas de case).</summary>
public readonly record struct QuestionRow(int Number, string Text, bool? Checked);

/// <summary>
/// Lignes numérotées des menus de Claude Code à l'écran, avec cases à cocher en choix multiple (textes et glyphes dans
/// <see cref="Screen"/>).
/// </summary>
public static partial class QuestionMenu
{
    [GeneratedRegex(@"^(\d+)\.\s*")]
    private static partial Regex Number();

    /// <summary>Ligne numérotée ("1. texte", case éventuelle), ou null.</summary>
    internal static QuestionRow? Numbered(string text)
    {
        var number = Number().Match(text);
        if (!number.Success || !int.TryParse(number.Groups[1].Value, out var value))
            return null;
        var rest = text[number.Length..];
        var box = Checkbox(rest);
        return new QuestionRow(value, box?.Text ?? rest, box?.Checked);
    }

    /// <summary>Case à cocher en tête de <paramref name="text"/> : cochée ou non, texte qui la suit ; null sans case.</summary>
    internal static (bool Checked, string Text)? Checkbox(string text)
    {
        bool check;
        if (text.StartsWith(Screen.Unchecked, StringComparison.Ordinal))
            check = false;
        else if (Screen.CheckedMarks.Any(mark => text.StartsWith(mark, StringComparison.Ordinal)))
            check = true;
        else
            return null;
        return (check, text[Screen.Unchecked.Length..].TrimStart());
    }
}
