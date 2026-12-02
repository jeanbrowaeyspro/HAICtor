using System.Globalization;
using System.Text;

namespace HAICtor.Core.Chat;

/// <summary>Options d'une recherche de texte : casse, mot entier, accents.</summary>
public readonly record struct TextSearchOptions(bool MatchCase, bool WholeWord, bool IgnoreAccents);

/// <summary>
/// Occurrences d'un texte cherché, sans chevauchement. Casse et accents sont ramenés caractère par caractère : une
/// occurrence a la longueur du texte cherché et sa position vaut dans le texte d'origine.
/// </summary>
public static class TextFinder
{
    /// <summary>Position de chaque occurrence de <paramref name="query"/> dans <paramref name="text"/>, dans l'ordre.</summary>
    public static List<int> Find(string text, string query, TextSearchOptions options)
    {
        var found = new List<int>();
        if (query.Length == 0 || text.Length < query.Length)
            return found;
        var haystack = Fold(text, options);
        var needle = Fold(query, options);
        for (var index = haystack.IndexOf(needle, StringComparison.Ordinal); index >= 0;
             index = haystack.IndexOf(needle, index, StringComparison.Ordinal))
        {
            if (!options.WholeWord || IsWholeWord(text, index, query.Length))
            {
                found.Add(index);
                index += query.Length;
            }
            else
            {
                index++;
            }
        }
        return found;
    }

    /// <summary>Texte ramené selon les options, de même longueur que l'original.</summary>
    private static string Fold(string text, TextSearchOptions options)
    {
        if (options.MatchCase && !options.IgnoreAccents)
            return text;
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var folded = options.IgnoreAccents ? WithoutAccent(c) : c;
            builder.Append(options.MatchCase ? folded : char.ToLowerInvariant(folded));
        }
        return builder.ToString();
    }

    /// <summary>Lettre de base d'une lettre accentuée ("é" : "e") ; tout autre caractère reste tel quel.</summary>
    private static char WithoutAccent(char c)
    {
        if (c < 128 || !char.IsLetter(c))
            return c;
        var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
        return decomposed.Length > 1 && CharUnicodeInfo.GetUnicodeCategory(decomposed[1]) == UnicodeCategory.NonSpacingMark
            ? decomposed[0]
            : c;
    }

    private static bool IsWholeWord(string text, int start, int length) =>
        (start == 0 || !IsWordChar(text[start - 1])) && (start + length == text.Length || !IsWordChar(text[start + length]));

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
