using System.Text;

namespace HAICtor.Core.Markdown;

/// <summary>
/// Éléments en ligne d'un bloc Markdown : `code`, *italique*, **gras**, ***les deux***, ~~barré~~, [liens](url),
/// &lt;url&gt; et adresses http(s) nues, échappements (\*), sauts de ligne forcés (deux espaces ou \ en fin de ligne).
/// Un retour à la ligne simple devient une espace. Le _ au milieu d'un mot (nom_de_variable) reste du texte.
/// </summary>
public static class MarkdownInlineParser
{
    private const string TrailingUrlPunctuation = ".,:;!?\"'*_~";

    public static IReadOnlyList<MarkdownInline> Parse(string text)
    {
        var result = new List<MarkdownInline>();
        var buffer = new StringBuilder();

        void Flush()
        {
            if (buffer.Length == 0)
                return;
            result.Add(new MarkdownText(buffer.ToString()));
            buffer.Clear();
        }

        void Add(MarkdownInline inline)
        {
            Flush();
            result.Add(inline);
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '\\' && next == '\n')
            {
                Add(new MarkdownLineBreak());
                i += 2;
            }
            else if (c == '\\' && IsAsciiPunctuation(next))
            {
                buffer.Append(next);
                i += 2;
            }
            else if (c == '\n')
            {
                var spaces = 0;
                while (spaces < buffer.Length && buffer[buffer.Length - 1 - spaces] == ' ')
                    spaces++;
                buffer.Length -= spaces;
                if (spaces >= 2)
                    Add(new MarkdownLineBreak());
                else
                    buffer.Append(' ');
                i++;
            }
            else if (c == '`')
            {
                if (CodeSpan(text, i) is { } span)
                {
                    Add(new MarkdownCode(span.Code));
                    i = span.End;
                }
                else
                {
                    var run = RunLength(text, i);
                    buffer.Append(text, i, run);
                    i += run;
                }
            }
            else if (c is '*' or '_' or '~')
            {
                if (Styled(text, i) is { } styled)
                {
                    Add(styled.Node);
                    i = styled.End;
                }
                else
                {
                    var run = RunLength(text, i);
                    buffer.Append(text, i, run);
                    i += run;
                }
            }
            else if ((c == '[' || (c == '!' && next == '[')) && Link(text, c == '!' ? i + 1 : i) is { } link)
            {
                Add(c == '!' && link.Node is MarkdownLink image ? new MarkdownImage(image.Url, image.Children) : link.Node);
                i = link.End;
            }
            else if (c == '<' && AngleLink(text, i) is { } angle)
            {
                Add(angle.Node);
                i = angle.End;
            }
            else if (c == 'h' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])) && BareUrl(text, i) is { } bare)
            {
                Add(bare.Node);
                i = bare.End;
            }
            else
            {
                buffer.Append(c);
                i++;
            }
        }
        // Espaces de fin de texte : jamais un saut de ligne.
        while (buffer.Length > 0 && buffer[^1] == ' ')
            buffer.Length--;
        Flush();
        return result;
    }

    private static bool IsAsciiPunctuation(char c) => c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c));

    private static int RunLength(string text, int start)
    {
        var end = start;
        while (end < text.Length && text[end] == text[start])
            end++;
        return end - start;
    }

    private static (string Code, int End)? CodeSpan(string text, int start)
    {
        var length = RunLength(text, start);
        var i = start + length;
        while (i < text.Length)
        {
            var close = text.IndexOf('`', i);
            if (close < 0)
                return null;
            var run = RunLength(text, close);
            if (run == length)
            {
                var code = text[(start + length)..close].Replace('\n', ' ');
                if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0)
                    code = code[1..^1];
                return (code, close + run);
            }
            i = close + run;
        }
        return null;
    }

    private static (MarkdownInline Node, int End)? Styled(string text, int start)
    {
        var marker = text[start];
        var run = RunLength(text, start);
        if (marker == '~' ? run != 2 : run > 3)
            return null;
        var contentStart = start + run;
        if (contentStart >= text.Length || char.IsWhiteSpace(text[contentStart]))
            return null;
        if (marker == '_' && start > 0 && char.IsLetterOrDigit(text[start - 1]))
            return null;
        var close = Closing(text, contentStart, marker, run);
        if (close < 0)
            return null;
        var children = Parse(text[contentStart..close]);
        MarkdownInline node = (marker, run) switch
        {
            ('~', _) => new MarkdownStyled(MarkdownStyle.Strikethrough, children),
            (_, 1) => new MarkdownStyled(MarkdownStyle.Italic, children),
            (_, 2) => new MarkdownStyled(MarkdownStyle.Bold, children),
            _ => new MarkdownStyled(MarkdownStyle.Bold, [new MarkdownStyled(MarkdownStyle.Italic, children)]),
        };
        return (node, close + run);
    }

    /// <summary>Position de la marque fermante (même caractère, même longueur, collée au texte), en sautant le code ; -1 sinon.</summary>
    private static int Closing(string text, int start, char marker, int length)
    {
        var i = start;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }
            if (c == '`' && CodeSpan(text, i) is { } span)
            {
                i = span.End;
                continue;
            }
            if (c != marker)
            {
                i++;
                continue;
            }
            var run = RunLength(text, i);
            var after = i + run;
            if (run == length && i > start && !char.IsWhiteSpace(text[i - 1])
                && (marker != '_' || after >= text.Length || !char.IsLetterOrDigit(text[after])))
                return i;
            i = after;
        }
        return -1;
    }

    private static (MarkdownInline Node, int End)? Link(string text, int open)
    {
        var close = Matching(text, open, '[', ']');
        if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(')
            return null;
        var end = Matching(text, close + 1, '(', ')');
        if (end < 0)
            return null;
        var destination = text[(close + 2)..end].Trim();
        var url = destination.StartsWith('<') && destination.IndexOf('>') is > 0 and var angle
            ? destination[1..angle]
            : destination.Split([' ', '\n'], 2)[0];
        var label = text[(open + 1)..close];
        return (new MarkdownLink(url, Parse(label.Length > 0 ? label : url)), end + 1);
    }

    /// <summary>Position du caractère fermant qui équilibre celui de <paramref name="open"/>, en sautant le code et les échappements ; -1 sinon.</summary>
    private static int Matching(string text, int open, char opening, char closing)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\')
                i++;
            else if (c == '`' && CodeSpan(text, i) is { } span)
                i = span.End - 1;
            else if (c == opening)
                depth++;
            else if (c == closing && --depth == 0)
                return i;
        }
        return -1;
    }

    private static (MarkdownInline Node, int End)? AngleLink(string text, int start)
    {
        var close = text.IndexOf('>', start);
        if (close < 0)
            return null;
        var url = text[(start + 1)..close];
        if (url.Any(char.IsWhiteSpace) || !(IsWebUrl(url) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
            return null;
        return (new MarkdownLink(url, [new MarkdownText(url)]), close + 1);
    }

    private static (MarkdownInline Node, int End)? BareUrl(string text, int start)
    {
        if (!IsWebUrl(text.AsSpan(start)))
            return null;
        var end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '`'))
            end++;
        while (end > start)
        {
            var last = text[end - 1];
            if (TrailingUrlPunctuation.Contains(last))
                end--;
            else if (last == ')' && text[start..end].Count(ch => ch == '(') < text[start..end].Count(ch => ch == ')'))
                end--;
            else
                break;
        }
        var url = text[start..end];
        return url.Length <= "https://".Length ? null : (new MarkdownLink(url, [new MarkdownText(url)]), end);
    }

    private static bool IsWebUrl(ReadOnlySpan<char> text) =>
        text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
