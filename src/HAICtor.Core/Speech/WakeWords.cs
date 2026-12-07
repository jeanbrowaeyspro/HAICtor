using System.Globalization;
using System.Text;

namespace HAICtor.Core.Speech;

/// <summary>
/// Mot clé du réveil de la dictée et mots de commande, écrits comme le moteur de reconnaissance les connaît : minuscules,
/// sans accents ni ponctuation. "HAICtor" n'est pas un mot du vocabulaire : il est reconnu comme "hector".
/// </summary>
public static class WakeWords
{
    public const string Default = "HAICtor";

    /// <summary>Mot qui arrête la dictée démarrée par le mot clé.</summary>
    public const string Stop = "stop";

    /// <summary>Mot qui envoie le texte dicté, juste après la dictée.</summary>
    public const string Send = "envoie";

    /// <summary>Mot qui absorbe tout le reste de la parole entendue.</summary>
    public const string Unknown = "[unk]";

    private static readonly Dictionary<string, string> Spoken = new(StringComparer.Ordinal) { ["haictor"] = "hector" };

    /// <summary>Mots du mot clé tels que le moteur les reconnaît ; vide si le mot clé ne contient aucun mot.</summary>
    public static IReadOnlyList<string> Words(string keyword) =>
        [.. Normalize(keyword).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => Spoken.GetValueOrDefault(word, word))];

    /// <summary>Phrase du mot clé telle que le moteur la rend.</summary>
    public static string Phrase(string keyword) => string.Join(' ', Words(keyword));

    /// <summary>
    /// Grammaire du moteur (JSON) : mot clé, "stop", "envoie" et un mot inconnu qui absorbe le reste. Moins de faux
    /// réveils, charge faible.
    /// </summary>
    public static string Grammar(string keyword) =>
        "[" + string.Join(", ", new[] { Phrase(keyword), Stop, Send, Unknown }.Select(word => "\"" + word + "\"")) + "]";

    /// <summary>Mots du mot clé absents du vocabulaire du moteur : le mot clé est refusé s'il y en a.</summary>
    public static IReadOnlyList<string> Missing(string keyword, IReadOnlySet<string> vocabulary) =>
        [.. Words(keyword).Where(word => !vocabulary.Contains(word))];

    /// <summary>Minuscules, sans accents (é → e), ponctuation et chiffres remplacés par des espaces.</summary>
    public static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            builder.Append(char.IsLetter(c) || c == '\'' ? char.ToLowerInvariant(c) : ' ');
        }
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
