using System.Globalization;
using System.Text;
using System.Text.Json;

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

    /// <summary>Mot qui suit le mot clé pour envoyer la saisie, dans la langue du modèle.</summary>
    public static string Send(bool french) => french ? "envoie" : "send";

    /// <summary>Mots de la commande d'envoi : le mot clé suivi de "envoie" ("hector envoie").</summary>
    public static IReadOnlyList<string> SendWords(string keyword, bool french) => [.. Words(keyword), Send(french)];

    /// <summary>Mot qui absorbe tout le reste de la parole entendue.</summary>
    public const string Unknown = "[unk]";

    private static readonly Dictionary<string, string> Spoken = new(StringComparer.Ordinal) { ["haictor"] = "hector" };

    /// <summary>Mots du mot clé tels que le moteur les reconnaît ; vide si le mot clé ne contient aucun mot.</summary>
    public static IReadOnlyList<string> Words(string keyword) =>
        [.. Normalize(keyword).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => Spoken.GetValueOrDefault(word, word))];

    /// <summary>Phrase du mot clé telle que le moteur la rend.</summary>
    public static string Phrase(string keyword) => string.Join(' ', Words(keyword));

    /// <summary>
    /// Grammaire du moteur (JSON) : mot clé, "stop", mot clé suivi de "envoie" et un mot inconnu qui absorbe le reste.
    /// Moins de faux réveils, charge faible.
    /// </summary>
    public static string Grammar(string keyword, bool french) =>
        "[" + string.Join(", ", new[] { Phrase(keyword), Stop, string.Join(' ', SendWords(keyword, french)), Unknown }
            .Select(word => "\"" + word + "\"")) + "]";

    /// <summary>La phrase reconnue finit par ces mots.</summary>
    public static bool EndsWith(string text, IReadOnlyList<string> words)
    {
        var heard = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return heard.Length >= words.Count && heard[^words.Count..].SequenceEqual(words);
    }

    /// <summary>Mots du mot clé absents du vocabulaire du moteur : le mot clé est refusé s'il y en a.</summary>
    public static IReadOnlyList<string> Missing(string keyword, IReadOnlySet<string> vocabulary) =>
        [.. Words(keyword).Where(word => !vocabulary.Contains(word))];

    /// <summary>
    /// Confiance minimale d'un mot reconnu selon la sensibilité : 0 (moins de faux réveils) demande 0,9, 100 (moins de
    /// mots manqués) se contente de 0,4.
    /// </summary>
    public static double MinimumConfidence(int sensitivity) => 0.9 - 0.5 * Math.Clamp(sensitivity, 0, 100) / 100.0;

    /// <summary>
    /// Résultat final du moteur (JSON de Vosk avec les mots) : texte reconnu, mot inconnu compris, et confiance du mot
    /// attendu le moins sûr. Texte vide si rien n'a été entendu.
    /// </summary>
    public static (string Text, double Confidence) Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
                return ("", 0);
            var words = result.EnumerateArray()
                .Select(word => (Word: word.GetProperty("word").GetString() ?? "", Conf: word.TryGetProperty("conf", out var conf) ? conf.GetDouble() : 1))
                .ToList();
            var known = words.Where(word => word.Word != Unknown).Select(word => word.Conf).DefaultIfEmpty(0);
            return (string.Join(' ', words.Select(word => word.Word)), known.Min());
        }
        catch (JsonException)
        {
            return ("", 0);
        }
    }

    /// <summary>
    /// Saisie sans les mots de commande que la dictée de Claude Code a écrits à la fin ("..., stop." → "...",
    /// "... Hector, envoie." → "..."), ponctuation qui les entoure comprise, majuscules, accents et "s" ou "e" final
    /// ignorés ("envoi", "envoies"). Saisie inchangée si elle ne finit pas par ces mots.
    /// </summary>
    public static string RemoveCommandWords(string draft, IReadOnlyList<string> words)
    {
        var text = draft;
        for (var index = words.Count - 1; index >= 0; index--)
        {
            var end = text.Length;
            while (end > 0 && !char.IsLetterOrDigit(text[end - 1]))
                end--;
            var start = end;
            while (start > 0 && char.IsLetterOrDigit(text[start - 1]))
                start--;
            if (start == end || Loose(Normalize(text[start..end])) != Loose(words[index]))
                return draft;
            text = text[..start];
        }
        return text.TrimEnd(',', ';', ':', ' ', '\t', '\r', '\n');
    }

    private static string Loose(string word) => word.TrimEnd('s', 'e');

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
