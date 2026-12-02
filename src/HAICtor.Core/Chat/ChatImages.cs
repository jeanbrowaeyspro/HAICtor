using HAICtor.Core.Markdown;

namespace HAICtor.Core.Chat;

/// <summary>
/// Images montrées dans le fil d'une conversation, dans l'ordre du fil : images jointes aux messages, images des
/// réponses de Claude, images envoyées par Claude (SendUserFile). La visionneuse passe de l'une à l'autre.
/// </summary>
public static class ChatImages
{
    /// <summary>Chemins des images du fil, chacun une seule fois (à sa première apparition).</summary>
    public static IReadOnlyList<string> Paths(IEnumerable<ChatItem> items) =>
        items.SelectMany(Of).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static IEnumerable<string> Of(ChatItem item) => item switch
    {
        ChatPromptItem prompt => Previews(prompt.Attachments),
        ChatFilesItem files => Previews(files.Files),
        ChatReplyItem reply => MarkdownParser.Parse(reply.Markdown).SelectMany(InBlock),
        _ => [],
    };

    private static IEnumerable<string> Previews(IEnumerable<ChatAttachment> files) =>
        files.Where(file => file.HasPreview).Select(file => file.Path);

    private static IEnumerable<string> InBlock(MarkdownBlock block) => block switch
    {
        MarkdownHeading heading => InInlines(heading.Inlines),
        MarkdownParagraph paragraph => InInlines(paragraph.Inlines),
        MarkdownList list => list.Items.SelectMany(entry => entry.Blocks).SelectMany(InBlock),
        MarkdownQuote quote => quote.Blocks.SelectMany(InBlock),
        MarkdownTable table => table.Header.Concat(table.Rows.SelectMany(row => row)).SelectMany(InInlines),
        _ => [],
    };

    private static IEnumerable<string> InInlines(IEnumerable<MarkdownInline> inlines) => inlines.SelectMany(inline => inline switch
    {
        MarkdownImage image when LocalImage.Path(image.Url) is { } path => [path],
        MarkdownStyled styled => InInlines(styled.Children),
        MarkdownLink link => InInlines(link.Children),
        _ => [],
    });
}
