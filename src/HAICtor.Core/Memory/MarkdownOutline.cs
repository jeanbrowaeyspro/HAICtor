using System.Text.RegularExpressions;

namespace HAICtor.Core.Memory;

/// <summary>
/// Section d'un fichier markdown : titre de niveau 1 à 3, texte complet de la section (ligne de titre, texte et
/// sous-sections comprises) et sous-sections.
/// </summary>
public sealed record MarkdownSection(int Level, string Title, string Text, IReadOnlyList<MarkdownSection> Children);

/// <summary>
/// Plan d'un fichier markdown par ses titres #, ## et ### : chaque titre est rattaché au titre précédent de niveau
/// plus élevé. Les titres plus profonds (####) restent dans le texte ; les lignes d'un bloc de code (``` ou ~~~)
/// ne sont jamais prises pour des titres.
/// </summary>
public static partial class MarkdownOutline
{
    public const int MaxLevel = 3;

    public static IReadOnlyList<MarkdownSection> Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var headings = FindHeadings(lines);
        return Build(lines, headings, 0, headings.Count, lines.Length);
    }

    /// <summary>Titres (ligne, niveau, texte) hors blocs de code.</summary>
    private static List<(int Line, int Level, string Title)> FindHeadings(string[] lines)
    {
        var headings = new List<(int, int, string)>();
        string? fence = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (Fence().Match(trimmed) is { Success: true } fenceMatch)
            {
                var marker = fenceMatch.Value[..3];
                if (fence is null)
                    fence = marker;
                else if (marker == fence)
                    fence = null;
                continue;
            }
            if (fence is not null)
                continue;
            if (Heading().Match(lines[i]) is { Success: true } match && match.Groups[1].Length <= MaxLevel)
                headings.Add((i, match.Groups[1].Length, ClosingHashes().Replace(match.Groups[2].Value, "")));
        }
        return headings;
    }

    /// <summary>Sections des titres [first, last[, la dernière s'arrêtant à la ligne <paramref name="endLine"/>.</summary>
    private static List<MarkdownSection> Build(string[] lines, List<(int Line, int Level, string Title)> headings,
        int first, int last, int endLine)
    {
        var sections = new List<MarkdownSection>();
        var index = first;
        while (index < last)
        {
            var (line, level, title) = headings[index];
            // La section va jusqu'au prochain titre de même niveau ou plus élevé.
            var next = index + 1;
            while (next < last && headings[next].Level > level)
                next++;
            var sectionEnd = next < last ? headings[next].Line : endLine;
            var text = string.Join("\n", lines[line..sectionEnd]).TrimEnd();
            sections.Add(new MarkdownSection(level, title, text, Build(lines, headings, index + 1, next, sectionEnd)));
            index = next;
        }
        return sections;
    }

    [GeneratedRegex(@"^ {0,3}(#{1,6})[ \t]+(.+?)[ \t]*$")]
    private static partial Regex Heading();

    /// <summary>Dièses de fermeture facultatifs ("## Titre ##"), précédés d'un espace : "C#" reste entier.</summary>
    [GeneratedRegex(@"[ \t]+#+$")]
    private static partial Regex ClosingHashes();

    [GeneratedRegex("^(```|~~~)")]
    private static partial Regex Fence();
}
