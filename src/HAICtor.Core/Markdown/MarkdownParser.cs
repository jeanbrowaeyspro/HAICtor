using System.Text;
using System.Text.RegularExpressions;

namespace HAICtor.Core.Markdown;

/// <summary>
/// Lecture du Markdown écrit par Claude (proche de CommonMark et GFM) : titres, paragraphes, blocs de code entre ```,
/// listes imbriquées, citations, traits, tableaux. Un bloc de code non fermé va jusqu'à la fin du texte (réponse en
/// cours d'écriture). Les éléments en ligne sont lus par <see cref="MarkdownInlineParser"/>.
/// </summary>
public static partial class MarkdownParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string text) => ParseBlocks(Lines(text));

    /// <summary>
    /// Blocs du premier niveau avec leurs lignes dans le texte (de 0, dernière comprise), pour situer les lignes
    /// modifiées d'un fichier dans son aperçu.
    /// </summary>
    public static IReadOnlyList<MarkdownSpan> ParseWithSpans(string text)
    {
        var spans = new List<(int First, int Last)>();
        var blocks = ParseBlocks(Lines(text), spans);
        return blocks.Select((block, index) => new MarkdownSpan(block, spans[index].First, spans[index].Last)).ToList();
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n');

    private static List<MarkdownBlock> ParseBlocks(IReadOnlyList<string> lines, List<(int First, int Last)>? spans = null)
    {
        var blocks = new List<MarkdownBlock>();
        var paragraph = new List<string>();
        var paragraphStart = 0;

        void Flush()
        {
            if (paragraph.Count == 0)
                return;
            blocks.Add(new MarkdownParagraph(MarkdownInlineParser.Parse(string.Join('\n', paragraph))));
            spans?.Add((paragraphStart, paragraphStart + paragraph.Count - 1));
            paragraph.Clear();
        }

        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            var start = i;
            if (IsBlank(line))
            {
                Flush();
                i++;
            }
            else if (FenceRegex().Match(line) is { Success: true } fence)
            {
                Flush();
                i = ReadFence(lines, i, fence, blocks);
            }
            else if (paragraph.Count > 0 && SetextRegex().Match(line) is { Success: true } setext)
            {
                blocks.Add(new MarkdownHeading(setext.Groups[1].Value[0] == '=' ? 1 : 2, MarkdownInlineParser.Parse(string.Join('\n', paragraph))));
                start = paragraphStart;
                paragraph.Clear();
                i++;
            }
            else if (HeadingRegex().Match(line) is { Success: true } heading)
            {
                Flush();
                blocks.Add(new MarkdownHeading(heading.Groups[1].Length, MarkdownInlineParser.Parse(heading.Groups[2].Value)));
                i++;
            }
            else if (RuleRegex().IsMatch(line))
            {
                Flush();
                blocks.Add(new MarkdownRule());
                i++;
            }
            else if (QuoteRegex().IsMatch(line))
            {
                Flush();
                var quoted = new List<string>();
                for (; i < lines.Count && QuoteRegex().Match(lines[i]) is { Success: true } quote; i++)
                    quoted.Add(quote.Groups[1].Value);
                blocks.Add(new MarkdownQuote(ParseBlocks(quoted)));
            }
            // Une liste peut couper un paragraphe, comme Claude l'écrit souvent ("Étapes :" puis "- ..."),
            // sauf une liste numérotée qui ne commence pas à 1 (une année en début de ligne).
            else if (ListMarker.Read(line) is { } marker && (paragraph.Count == 0 || !marker.Ordered || marker.Number == 1))
            {
                Flush();
                i = ReadList(lines, i, blocks);
            }
            else if (i + 1 < lines.Count && line.Contains('|') && Alignments(lines[i + 1]) is { } alignments
                     && SplitRow(line).Count == alignments.Count)
            {
                Flush();
                i = ReadTable(lines, i, alignments, blocks);
            }
            else
            {
                if (paragraph.Count == 0)
                    paragraphStart = i;
                paragraph.Add(line.TrimStart());
                i++;
            }
            // Bloc lu à partir de cette ligne ; le paragraphe vidé avant lui a déjà sa place.
            if (spans is not null && blocks.Count > spans.Count)
                spans.Add((start, i - 1));
        }
        Flush();
        return blocks;
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    private static int Indentation(string line) => line.Length - line.TrimStart(' ').Length;

    /// <summary>Début d'un bloc qui arrête la suite paresseuse d'un élément de liste.</summary>
    private static bool StartsBlock(string line) =>
        FenceRegex().IsMatch(line) || HeadingRegex().IsMatch(line) || RuleRegex().IsMatch(line) || QuoteRegex().IsMatch(line);

    private static int ReadFence(IReadOnlyList<string> lines, int start, Match fence, List<MarkdownBlock> blocks)
    {
        var indent = fence.Groups[1].Length;
        var marker = fence.Groups[2].Value;
        var language = fence.Groups[3].Value.Trim().Split(' ', 2)[0];
        var code = new List<string>();
        var i = start + 1;
        for (; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart(' ');
            if (Indentation(line) <= 3 && trimmed.StartsWith(marker, StringComparison.Ordinal) && trimmed.TrimEnd().All(c => c == marker[0]))
            {
                i++;
                break;
            }
            code.Add(line[Math.Min(indent, Indentation(line))..]);
        }
        blocks.Add(new MarkdownCodeBlock(language, string.Join('\n', code)));
        return i;
    }

    private static int ReadList(IReadOnlyList<string> lines, int start, List<MarkdownBlock> blocks)
    {
        var first = ListMarker.Read(lines[start])!;
        var items = new List<List<string>> { new() { first.Content } };
        var contentIndent = first.ContentIndent;
        var i = start + 1;
        for (; i < lines.Count; i++)
        {
            var line = lines[i];
            var current = items[^1];
            if (IsBlank(line))
            {
                current.Add("");
                continue;
            }
            if (Indentation(line) >= contentIndent)
            {
                current.Add(line[contentIndent..]);
                continue;
            }
            if (!RuleRegex().IsMatch(line) && ListMarker.Read(line) is { } marker && marker.Ordered == first.Ordered)
            {
                items.Add([marker.Content]);
                contentIndent = marker.ContentIndent;
                continue;
            }
            // Suite paresseuse : ligne collée au texte de l'élément, sans retrait.
            if (!IsBlank(lines[i - 1]) && !StartsBlock(line) && ListMarker.Read(line) is null)
            {
                current.Add(line.TrimStart());
                continue;
            }
            break;
        }
        blocks.Add(new MarkdownList(first.Ordered, first.Number, items.Select(item => new MarkdownListItem(ParseBlocks(item))).ToList()));
        return i;
    }

    private static int ReadTable(IReadOnlyList<string> lines, int start, IReadOnlyList<MarkdownAlignment> alignments, List<MarkdownBlock> blocks)
    {
        var header = Cells(lines[start], alignments.Count);
        var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
        var i = start + 2;
        for (; i < lines.Count && !IsBlank(lines[i]) && lines[i].Contains('|') && !StartsBlock(lines[i]); i++)
            rows.Add(Cells(lines[i], alignments.Count));
        blocks.Add(new MarkdownTable(header, alignments, rows));
        return i;
    }

    /// <summary>Cellules d'une ligne de tableau, autant que de colonnes.</summary>
    private static IReadOnlyList<IReadOnlyList<MarkdownInline>> Cells(string line, int count)
    {
        var cells = SplitRow(line);
        return Enumerable.Range(0, count).Select(index => MarkdownInlineParser.Parse(index < cells.Count ? cells[index] : "")).ToList();
    }

    /// <summary>Alignement des colonnes lu dans la ligne de séparation d'un tableau (|---|:--:|), null si ce n'en est pas une.</summary>
    private static IReadOnlyList<MarkdownAlignment>? Alignments(string line)
    {
        if (!line.Contains('-'))
            return null;
        var cells = SplitRow(line);
        if (cells.Count == 0 || cells.Any(cell => !DelimiterRegex().IsMatch(cell)))
            return null;
        if (cells.Count == 1 && !line.Contains('|'))
            return null;
        return cells.Select(cell => cell.StartsWith(':') && cell.EndsWith(':') ? MarkdownAlignment.Center
            : cell.EndsWith(':') ? MarkdownAlignment.Right : MarkdownAlignment.Left).ToList();
    }

    /// <summary>Découpe une ligne de tableau aux | qui ne sont ni échappés ni dans du code.</summary>
    private static List<string> SplitRow(string line)
    {
        var text = line.Trim();
        if (text.StartsWith('|'))
            text = text[1..];
        if (text.EndsWith('|') && !text.EndsWith("\\|", StringComparison.Ordinal))
            text = text[..^1];
        var cells = new List<string>();
        var cell = new StringBuilder();
        var inCode = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (c == '|' && !inCode)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                if (c == '`')
                    inCode = !inCode;
                cell.Append(c);
            }
        }
        cells.Add(cell.ToString().Trim());
        return cells;
    }

    /// <summary>Marque d'un élément de liste : "- ", "* ", "+ ", "1. " ou "1) ".</summary>
    private sealed record ListMarker(bool Ordered, int Number, int ContentIndent, string Content)
    {
        public static ListMarker? Read(string line)
        {
            var match = ListRegex().Match(line);
            if (!match.Success)
                return null;
            var space = match.Groups["space"].Value;
            var rest = match.Groups["rest"].Value;
            // Plus de 4 espaces après la marque : le contenu commence après la première.
            if (space.Length is 0 or > 4)
            {
                rest = space.Length == 0 ? rest : space[1..] + rest;
                space = " ";
            }
            var ordered = match.Groups["number"].Success;
            var number = ordered && int.TryParse(match.Groups["number"].Value, out var value) ? value : 1;
            return new ListMarker(ordered, number, match.Groups["indent"].Length + match.Groups["marker"].Length + space.Length, rest);
        }
    }

    [GeneratedRegex(@"^( {0,3})(`{3,}|~{3,})([^`]*)$")]
    private static partial Regex FenceRegex();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ ]+(.*?))?(?:[ ]+#+)?[ ]*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^ {0,3}(=+|-+)[ ]*$")]
    private static partial Regex SetextRegex();

    [GeneratedRegex(@"^ {0,3}(?:(?:\*[ ]*){3,}|(?:-[ ]*){3,}|(?:_[ ]*){3,})$")]
    private static partial Regex RuleRegex();

    [GeneratedRegex(@"^ {0,3}>[ ]?(.*)$")]
    private static partial Regex QuoteRegex();

    [GeneratedRegex(@"^(?<indent> {0,3})(?<marker>[-*+]|(?<number>\d{1,9})[.)])(?:(?<space> +)(?<rest>.*)|(?<rest>)$)")]
    private static partial Regex ListRegex();

    [GeneratedRegex(@"^:?-+:?$")]
    private static partial Regex DelimiterRegex();
}
