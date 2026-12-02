using System.Globalization;
using System.Net;
using System.Text;
using HAICtor.Core.Markdown;

namespace HAICtor.Core.Preview;

/// <summary>Couleurs et police de la page d'aperçu, prises dans le thème de HAICtor (couleurs CSS #rrggbb).</summary>
public sealed record PreviewTheme(
    bool Dark, string Background, string Text, string Muted, string Border, string CodeBackground, string Link,
    string Added, string Removed, string FontFamily, double FontSize)
{
    public static PreviewTheme Light { get; } = new(false, "#ffffff", "#1b1b1b", "#616161", "#e0e0e0", "#f3f3f3", "#0f6cbd",
        "#2e7d32", "#c62828", "Segoe UI", 14);
}

/// <summary>
/// Page HTML d'aperçu d'un fichier Markdown : rendu des blocs lus par <see cref="MarkdownParser"/>, schémas Mermaid
/// dessinés par mermaid.js, et si demandé les modifications non commitées (blocs modifiés marqués, texte supprimé
/// barré à sa place). Le texte n'est jamais repris tel quel : tout est échappé, seuls les liens web, mailto et
/// relatifs sont gardés.
/// </summary>
public static class MarkdownHtml
{
    /// <param name="baseUrl">Adresse du dossier du fichier, pour ses images et liens relatifs ; null : aucune.</param>
    /// <param name="mermaidScript">Adresse de mermaid.js, chargé seulement s'il y a un schéma.</param>
    public static string Page(string markdown, PreviewTheme theme, MarkdownChanges? changes, string? baseUrl, string mermaidScript)
    {
        var body = new StringBuilder();
        var spans = MarkdownParser.ParseWithSpans(markdown);
        var removed = (changes?.Removed ?? new Dictionary<int, IReadOnlyList<string>>()).OrderBy(pair => pair.Key).ToList();
        var nextRemoved = 0;
        var hasMermaid = false;
        foreach (var span in spans)
        {
            for (; nextRemoved < removed.Count && removed[nextRemoved].Key <= span.LastLine; nextRemoved++)
                Removed(body, removed[nextRemoved].Value);
            var changed = changes is not null && Enumerable.Range(span.FirstLine, span.LastLine - span.FirstLine + 1).Any(changes.Added.Contains);
            if (changed)
                body.Append("<div class=\"changed\">");
            hasMermaid |= Block(body, span.Block, mermaid: true);
            if (changed)
                body.Append("</div>");
            body.Append('\n');
        }
        for (; nextRemoved < removed.Count; nextRemoved++)
            Removed(body, removed[nextRemoved].Value);

        var page = new StringBuilder();
        page.Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\">");
        if (baseUrl is not null)
            page.Append("<base href=\"").Append(Attribute(baseUrl)).Append("\">");
        page.Append("<style>").Append(Style(theme)).Append("</style></head>\n<body><article>\n");
        page.Append(body);
        page.Append("</article>\n");
        if (hasMermaid)
        {
            page.Append("<script src=\"").Append(Attribute(mermaidScript)).Append("\"></script>\n<script>mermaid.initialize({startOnLoad:false,securityLevel:'strict',theme:'")
                .Append(theme.Dark ? "dark" : "default").Append("'});mermaid.run({querySelector:'pre.mermaid'});</script>\n");
        }
        page.Append("</body></html>\n");
        return page.ToString();
    }

    private static void Removed(StringBuilder body, IReadOnlyList<string> lines)
    {
        body.Append("<div class=\"removed\">");
        foreach (var block in MarkdownParser.Parse(string.Join('\n', lines)))
            Block(body, block, mermaid: false);
        body.Append("</div>\n");
    }

    /// <summary>Écrit le bloc ; vrai s'il contient un schéma Mermaid à dessiner.</summary>
    private static bool Block(StringBuilder html, MarkdownBlock block, bool mermaid)
    {
        var hasMermaid = false;
        switch (block)
        {
            case MarkdownHeading heading:
                var level = Math.Clamp(heading.Level, 1, 6).ToString(CultureInfo.InvariantCulture);
                html.Append("<h").Append(level).Append('>');
                Inlines(html, heading.Inlines);
                html.Append("</h").Append(level).Append('>');
                break;
            case MarkdownParagraph paragraph:
                html.Append("<p>");
                Inlines(html, paragraph.Inlines);
                html.Append("</p>");
                break;
            case MarkdownCodeBlock code when mermaid && code.Language.Equals("mermaid", StringComparison.OrdinalIgnoreCase):
                html.Append("<pre class=\"mermaid\">").Append(Text(code.Code)).Append("</pre>");
                hasMermaid = true;
                break;
            case MarkdownCodeBlock code:
                html.Append("<pre><code>").Append(Text(code.Code)).Append("</code></pre>");
                break;
            case MarkdownList list:
                html.Append(list.Ordered
                    ? $"<ol start=\"{list.Start.ToString(CultureInfo.InvariantCulture)}\">"
                    : "<ul>");
                foreach (var item in list.Items)
                {
                    html.Append("<li>");
                    foreach (var child in item.Blocks)
                        hasMermaid |= Block(html, child, mermaid);
                    html.Append("</li>");
                }
                html.Append(list.Ordered ? "</ol>" : "</ul>");
                break;
            case MarkdownQuote quote:
                html.Append("<blockquote>");
                foreach (var child in quote.Blocks)
                    hasMermaid |= Block(html, child, mermaid);
                html.Append("</blockquote>");
                break;
            case MarkdownTable table:
                html.Append("<table><thead><tr>");
                for (var i = 0; i < table.Header.Count; i++)
                    Cell(html, "th", table.Header[i], table.Alignments[i]);
                html.Append("</tr></thead><tbody>");
                foreach (var row in table.Rows)
                {
                    html.Append("<tr>");
                    for (var i = 0; i < row.Count; i++)
                        Cell(html, "td", row[i], table.Alignments[Math.Min(i, table.Alignments.Count - 1)]);
                    html.Append("</tr>");
                }
                html.Append("</tbody></table>");
                break;
            default:
                html.Append("<hr>");
                break;
        }
        return hasMermaid;
    }

    private static void Cell(StringBuilder html, string tag, IReadOnlyList<MarkdownInline> inlines, MarkdownAlignment alignment)
    {
        html.Append('<').Append(tag);
        if (alignment != MarkdownAlignment.Left)
            html.Append(" style=\"text-align:").Append(alignment == MarkdownAlignment.Center ? "center" : "right").Append('"');
        html.Append('>');
        Inlines(html, inlines);
        html.Append("</").Append(tag).Append('>');
    }

    private static void Inlines(StringBuilder html, IEnumerable<MarkdownInline> inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case MarkdownText text:
                    html.Append(Text(text.Text));
                    break;
                case MarkdownCode code:
                    html.Append("<code>").Append(Text(code.Code)).Append("</code>");
                    break;
                case MarkdownStyled styled:
                    var tag = styled.Style switch
                    {
                        MarkdownStyle.Bold => "strong",
                        MarkdownStyle.Italic => "em",
                        _ => "del",
                    };
                    html.Append('<').Append(tag).Append('>');
                    Inlines(html, styled.Children);
                    html.Append("</").Append(tag).Append('>');
                    break;
                case MarkdownLink link when SafeUrl(link.Url) is { } url:
                    html.Append("<a href=\"").Append(Attribute(url)).Append("\">");
                    Inlines(html, link.Children);
                    html.Append("</a>");
                    break;
                case MarkdownLink link:
                    Inlines(html, link.Children);
                    break;
                case MarkdownImage image when SafeUrl(image.Url) is { } source:
                    html.Append("<img src=\"").Append(Attribute(source)).Append("\" alt=\"")
                        .Append(Attribute(PlainText(image.Children))).Append("\">");
                    break;
                case MarkdownImage image:
                    Inlines(html, image.Children);
                    break;
                case MarkdownLineBreak:
                    html.Append("<br>");
                    break;
            }
        }
    }

    private static string PlainText(IEnumerable<MarkdownInline> inlines) => string.Concat(inlines.Select(inline => inline switch
    {
        MarkdownText text => text.Text,
        MarkdownCode code => code.Code,
        MarkdownStyled styled => PlainText(styled.Children),
        MarkdownLink link => PlainText(link.Children),
        MarkdownImage image => PlainText(image.Children),
        _ => " ",
    }));

    /// <summary>Lien gardé : web, mailto, ancre ou chemin relatif ; tout autre schéma (javascript:, file:) est retiré.</summary>
    internal static string? SafeUrl(string url)
    {
        var trimmed = url.Trim();
        if (trimmed.Length == 0)
            return null;
        var colon = trimmed.IndexOf(':');
        var slash = trimmed.IndexOfAny(['/', '?', '#']);
        if (colon < 0 || (slash >= 0 && slash < colon))
            return trimmed;
        var scheme = trimmed[..colon];
        return scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : null;
    }

    private static string Text(string text) => WebUtility.HtmlEncode(text);

    private static string Attribute(string text) => WebUtility.HtmlEncode(text);

    private static string Style(PreviewTheme theme) => string.Create(CultureInfo.InvariantCulture, $$"""
        :root { color-scheme: {{(theme.Dark ? "dark" : "light")}}; }
        html, body { margin: 0; background: {{theme.Background}}; color: {{theme.Text}}; }
        body { font-family: "{{theme.FontFamily}}", "Segoe UI", sans-serif; font-size: {{theme.FontSize}}px; line-height: 1.5; }
        article { padding: 16px 24px 32px 24px; max-width: 980px; }
        h1, h2, h3, h4, h5, h6 { font-weight: 600; margin: 1.1em 0 0.4em 0; line-height: 1.25; }
        h1 { font-size: 1.6em; border-bottom: 1px solid {{theme.Border}}; padding-bottom: 0.2em; }
        h2 { font-size: 1.35em; border-bottom: 1px solid {{theme.Border}}; padding-bottom: 0.15em; }
        h3 { font-size: 1.15em; }
        p { margin: 0 0 0.7em 0; }
        li > p { margin: 0.15em 0; }
        a { color: {{theme.Link}}; }
        code { font-family: "Cascadia Mono", Consolas, monospace; font-size: 0.92em; background: {{theme.CodeBackground}}; padding: 0.05em 0.3em; border-radius: 4px; }
        pre { background: {{theme.CodeBackground}}; padding: 10px 12px; border-radius: 6px; overflow-x: auto; }
        pre code { background: none; padding: 0; }
        pre.mermaid { background: none; text-align: center; }
        blockquote { margin: 0 0 0.7em 0; padding: 0 0 0 12px; border-left: 3px solid {{theme.Border}}; color: {{theme.Muted}}; }
        table { border-collapse: collapse; margin: 0 0 0.9em 0; }
        th, td { border: 1px solid {{theme.Border}}; padding: 4px 8px; vertical-align: top; }
        th { background: {{theme.CodeBackground}}; font-weight: 600; }
        hr { border: none; border-top: 1px solid {{theme.Border}}; margin: 1em 0; }
        img { max-width: 100%; }
        .changed { border-left: 3px solid {{theme.Added}}; margin-left: -13px; padding-left: 10px; background: color-mix(in srgb, {{theme.Added}} 9%, transparent); }
        .removed { border-left: 3px solid {{theme.Removed}}; margin: 0 0 0.7em -13px; padding-left: 10px; color: {{theme.Muted}}; text-decoration: line-through; background: color-mix(in srgb, {{theme.Removed}} 8%, transparent); }
        .removed * { text-decoration: line-through; }
        """);
}
