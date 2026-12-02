namespace HAICtor.Core.Chat.Input;

/// <summary>
/// En-tête YAML ("front matter") d'une commande ou d'un skill de Claude Code : les lignes "clé: valeur" de premier
/// niveau entre deux lignes "---" en tête du fichier, guillemets simples ou doubles retirés.
/// </summary>
public static class FrontMatter
{
    private const string Fence = "---";

    /// <summary>Clés et valeurs de l'en-tête, vide sans en-tête ou si le fichier est illisible.</summary>
    public static IReadOnlyDictionary<string, string> Read(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // Lecture en flux : arrêtée à la seconde ligne "---", sans lire le corps du fichier.
            var inHeader = false;
            foreach (var line in File.ReadLines(file))
            {
                var isFence = line.Trim() == Fence;
                if (!inHeader && !isFence)
                    break;
                if (isFence)
                {
                    if (inHeader)
                        break;
                    inHeader = true;
                    continue;
                }
                var colon = line.IndexOf(':');
                if (colon <= 0 || char.IsWhiteSpace(line[0]))
                    continue;
                values[line[..colon].Trim()] = Unquote(line[(colon + 1)..].Trim());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            values.Clear();
        }
        return values;
    }

    /// <summary>Première ligne de texte après l'en-tête, titre Markdown sans ses "#", vide s'il n'y en a pas.</summary>
    public static string FirstLine(string file)
    {
        var lines = ReadLines(file);
        var start = 0;
        if (lines.Count > 0 && lines[0].Trim() == Fence)
            start = lines.FindIndex(1, line => line.Trim() == Fence) + 1;
        return lines.Skip(Math.Max(start, 0)).Select(line => line.Trim().TrimStart('#').Trim()).FirstOrDefault(line => line.Length > 0) ?? "";
    }

    /// <summary>Texte qui suit l'en-tête (tout le fichier s'il n'en a pas), vide si le fichier est illisible.</summary>
    public static string Body(string file)
    {
        var lines = ReadLines(file);
        var start = 0;
        if (lines.Count > 0 && lines[0].Trim() == Fence && lines.FindIndex(1, line => line.Trim() == Fence) is var end and > 0)
            start = end + 1;
        return string.Join("\n", lines.Skip(start)).Trim('\n', '\r');
    }

    /// <summary>
    /// Valeur écrite dans un en-tête : entre guillemets simples (sans séquence d'échappement en YAML, apostrophe
    /// doublée) dès qu'elle pourrait être mal lue.
    /// </summary>
    public static string Quote(string value) =>
        value.Length == 0 || value.IndexOfAny([':', '#', '"', '\'', '[', ']', '{', '}', ',', '&', '*', '!', '|', '>', '%', '@', '`', '\\']) >= 0
            || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || value[0] == '-' || value[0] == '?'
            ? "'" + value.Replace("'", "''") + "'"
            : value;

    private static string Unquote(string value) => value switch
    {
        ['\'', .., '\''] when value.Length > 1 => value[1..^1].Replace("''", "'"),
        ['"', .., '"'] when value.Length > 1 => value[1..^1].Replace("\\\"", "\""),
        _ => value,
    };

    private static List<string> ReadLines(string file)
    {
        try
        {
            return File.ReadAllLines(file).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
