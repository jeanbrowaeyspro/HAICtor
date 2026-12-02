using System.Runtime.CompilerServices;
using System.Text;
using HAICtor.Core.Markdown;

namespace HAICtor.Core.Chat;

/// <summary>
/// Textes du fil où cherche <see cref="ChatSearch"/> : pour chaque élément, les objets affichés (l'élément lui-même,
/// une étape d'un groupe, une ligne d'une réponse) et le texte que l'écran en montre.
/// </summary>
public static class ChatSearchText
{
    private static readonly ConditionalWeakTable<ChatReplyItem, string> ReplyTexts = [];

    /// <summary>Objets affichés de <paramref name="item"/> et leur texte, dans l'ordre de l'écran.</summary>
    public static IEnumerable<(object Source, string Text)> Of(ChatItem item, bool showThinking)
    {
        switch (item)
        {
            case ChatPromptItem prompt:
                yield return (prompt, prompt.Text);
                break;
            case ChatReplyItem reply:
                yield return (reply, ReplyTexts.GetValue(reply, r => Plain(r.Markdown)));
                break;
            case ChatFilesItem files:
                yield return (files, files.Caption);
                break;
            case ChatNoticeItem notice:
                yield return (notice, notice.Detail);
                break;
            case ChatSummaryItem summary:
                yield return (summary, summary.Text);
                break;
            case ChatThinkingItem thinking when showThinking:
                yield return (thinking, thinking.Text);
                break;
            case ChatStepsItem steps:
                foreach (var entry in steps.Entries)
                {
                    if (entry is ChatStepItem step)
                        yield return (step, step.Text);
                    else if (entry is ChatThinkingItem stepThinking && showThinking)
                        yield return (stepThinking, stepThinking.Text);
                }
                break;
            case ChatAnswerItem answer:
                foreach (var line in answer.Lines)
                    yield return (line, line.Answer);
                break;
        }
    }

    /// <summary>
    /// Texte affiché d'un Markdown : celui des blocs, chacun suivi d'un saut de ligne, comme le document du fil le
    /// rend (une image locale montrée n'a pas de texte).
    /// </summary>
    public static string Plain(string markdown)
    {
        var builder = new StringBuilder(markdown.Length);
        AddBlocks(builder, MarkdownParser.Parse(markdown));
        return builder.ToString();
    }

    private static void AddBlocks(StringBuilder builder, IEnumerable<MarkdownBlock> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MarkdownHeading heading:
                    AddLine(builder, heading.Inlines);
                    break;
                case MarkdownParagraph paragraph:
                    AddLine(builder, paragraph.Inlines);
                    break;
                case MarkdownCodeBlock code:
                    builder.Append(code.Code).Append('\n');
                    break;
                case MarkdownList list:
                    foreach (var listItem in list.Items)
                        AddBlocks(builder, listItem.Blocks);
                    break;
                case MarkdownQuote quote:
                    AddBlocks(builder, quote.Blocks);
                    break;
                case MarkdownTable table:
                    foreach (var row in table.Rows.Prepend(table.Header))
                        foreach (var cell in row)
                            AddLine(builder, cell);
                    break;
                default:
                    builder.Append('\n');
                    break;
            }
        }
    }

    private static void AddLine(StringBuilder builder, IEnumerable<MarkdownInline> inlines)
    {
        AddInlines(builder, inlines);
        builder.Append('\n');
    }

    private static void AddInlines(StringBuilder builder, IEnumerable<MarkdownInline> inlines)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case MarkdownText text:
                    builder.Append(text.Text);
                    break;
                case MarkdownCode code:
                    builder.Append(code.Code);
                    break;
                case MarkdownStyled styled:
                    AddInlines(builder, styled.Children);
                    break;
                case MarkdownLink link:
                    AddInlines(builder, link.Children);
                    break;
                case MarkdownImage image when LocalImage.Path(image.Url) is null:
                    AddInlines(builder, image.Children);
                    break;
                case MarkdownLineBreak:
                    builder.Append('\n');
                    break;
            }
        }
    }
}
