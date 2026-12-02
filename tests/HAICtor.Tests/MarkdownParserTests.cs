using HAICtor.Core.Markdown;

namespace HAICtor.Tests;

public class MarkdownParserTests
{
    /// <summary>Texte brut d'une suite d'éléments en ligne, mises en forme notées comme en Markdown.</summary>
    private static string Flat(IEnumerable<MarkdownInline> inlines) => string.Concat(inlines.Select(inline => inline switch
    {
        MarkdownText text => text.Text,
        MarkdownCode code => $"`{code.Code}`",
        MarkdownStyled { Style: MarkdownStyle.Bold } styled => $"**{Flat(styled.Children)}**",
        MarkdownStyled { Style: MarkdownStyle.Italic } styled => $"*{Flat(styled.Children)}*",
        MarkdownStyled styled => $"~~{Flat(styled.Children)}~~",
        MarkdownLink link => $"[{Flat(link.Children)}]({link.Url})",
        MarkdownImage image => $"![{Flat(image.Children)}]({image.Url})",
        MarkdownLineBreak => "<br>",
        _ => "?",
    }));

    private static string Inline(string text) => Flat(MarkdownInlineParser.Parse(text));

    [Theory]
    [InlineData("du **gras** et de l'*italique*", "du **gras** et de l'*italique*")]
    [InlineData("__gras__ _italique_ ***les deux***", "**gras** *italique* ***les deux***")]
    [InlineData("nom_de_variable et snake_case_", "nom_de_variable et snake_case_")]
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]
    [InlineData("*a **b** c*", "*a **b** c*")]
    [InlineData("`x * y` et ``a ` b``", "`x * y` et `a ` b`")]
    [InlineData("\\*pas italique\\*", "*pas italique*")]
    [InlineData("~~barré~~ et ~seul~", "~~barré~~ et ~seul~")]
    [InlineData("[doc](https://exemple.fr/a_b \"titre\") fin", "[doc](https://exemple.fr/a_b) fin")]
    [InlineData("voir https://exemple.fr/page_1. Puis", "voir [https://exemple.fr/page_1](https://exemple.fr/page_1). Puis")]
    [InlineData("(https://exemple.fr/x)", "([https://exemple.fr/x](https://exemple.fr/x))")]
    [InlineData("<https://exemple.fr>", "[https://exemple.fr](https://exemple.fr)")]
    [InlineData("vue ![Écran *IHM*](<C:\\Captures\\écran 1.png>) fin", "vue ![Écran *IHM*](C:\\Captures\\écran 1.png) fin")]
    [InlineData("ligne 1\nligne 2", "ligne 1 ligne 2")]
    [InlineData("ligne 1  \nligne 2\\\nligne 3", "ligne 1<br>ligne 2<br>ligne 3")]
    [InlineData("**pas fermé", "**pas fermé")]
    [InlineData("`code pas fermé", "`code pas fermé")]
    public void Inlines(string markdown, string expected) => Assert.Equal(expected, Inline(markdown));

    [Fact]
    public void Inlines_NestBoldInItalicAndKeepEscapesAsText()
    {
        var styled = Assert.IsType<MarkdownStyled>(Assert.Single(MarkdownInlineParser.Parse("*a **b** c*")));
        Assert.Equal(MarkdownStyle.Italic, styled.Style);
        Assert.Contains(styled.Children, child => child is MarkdownStyled { Style: MarkdownStyle.Bold });

        Assert.Equal("*pas italique*", Assert.IsType<MarkdownText>(Assert.Single(MarkdownInlineParser.Parse("\\*pas italique\\*"))).Text);
    }

    [Fact]
    public void Blocks_HeadingsParagraphsAndRules()
    {
        var blocks = MarkdownParser.Parse("# Titre #\n\nUn paragraphe\nsur deux lignes.\n\n---\n\nSous-titre\n---\n### Trois");

        Assert.Collection(blocks,
            block => Assert.Equal((1, "Titre"), (((MarkdownHeading)block).Level, Flat(((MarkdownHeading)block).Inlines))),
            block => Assert.Equal("Un paragraphe sur deux lignes.", Flat(((MarkdownParagraph)block).Inlines)),
            block => Assert.IsType<MarkdownRule>(block),
            block => Assert.Equal((2, "Sous-titre"), (((MarkdownHeading)block).Level, Flat(((MarkdownHeading)block).Inlines))),
            block => Assert.Equal(3, ((MarkdownHeading)block).Level));
        Assert.IsType<MarkdownParagraph>(Assert.Single(MarkdownParser.Parse("#hashtag")));
    }

    [Fact]
    public void Blocks_FencedCodeKeepsTextAsIs()
    {
        var code = Assert.IsType<MarkdownCodeBlock>(Assert.Single(MarkdownParser.Parse("```pascal\r\nIF a THEN\r\n    b := *c*;\r\nEND_IF\r\n```")));
        Assert.Equal("pascal", code.Language);
        Assert.Equal("IF a THEN\n    b := *c*;\nEND_IF", code.Code);

        // Réponse en cours d'écriture : le bloc va jusqu'à la fin.
        var open = Assert.IsType<MarkdownCodeBlock>(Assert.Single(MarkdownParser.Parse("~~~\nligne")));
        Assert.Equal(("", "ligne"), (open.Language, open.Code));
    }

    [Fact]
    public void Blocks_NestedListsAfterAParagraph()
    {
        var blocks = MarkdownParser.Parse("Étapes :\n- un\n  - un bis\n  suite\n- deux\n\n3. trois\n4. quatre");

        Assert.Equal("Étapes :", Flat(((MarkdownParagraph)blocks[0]).Inlines));
        var bullets = Assert.IsType<MarkdownList>(blocks[1]);
        Assert.False(bullets.Ordered);
        Assert.Equal(2, bullets.Items.Count);
        var first = bullets.Items[0].Blocks;
        Assert.Equal("un", Flat(((MarkdownParagraph)first[0]).Inlines));
        var nested = Assert.IsType<MarkdownList>(first[1]);
        Assert.Equal("un bis suite", Flat(((MarkdownParagraph)Assert.Single(nested.Items).Blocks[0]).Inlines));

        var numbered = Assert.IsType<MarkdownList>(blocks[2]);
        Assert.True(numbered.Ordered);
        Assert.Equal(3, numbered.Start);
        Assert.Equal(2, numbered.Items.Count);

        // Une année en début de ligne ne coupe pas un paragraphe.
        Assert.IsType<MarkdownParagraph>(Assert.Single(MarkdownParser.Parse("Livré en\n2026. Fin")));
    }

    [Fact]
    public void Blocks_ListItemWithCodeBlock()
    {
        var list = Assert.IsType<MarkdownList>(Assert.Single(MarkdownParser.Parse("1. Lancer :\n   ```\n   dotnet test\n   ```\n2. Fin")));
        Assert.Equal("dotnet test", Assert.IsType<MarkdownCodeBlock>(list.Items[0].Blocks[1]).Code);
        Assert.Equal(2, list.Items.Count);
    }

    [Fact]
    public void Blocks_QuoteAndTable()
    {
        var blocks = MarkdownParser.Parse("> cité **gras**\n> suite\n\n| Nom | Valeur `a|b` |\n|:---|---:|\n| x | 1 |\n| y \\| z |\nAprès");

        var quote = Assert.IsType<MarkdownQuote>(blocks[0]);
        Assert.Equal("cité **gras** suite", Flat(((MarkdownParagraph)Assert.Single(quote.Blocks)).Inlines));

        var table = Assert.IsType<MarkdownTable>(blocks[1]);
        Assert.Equal(["Nom", "Valeur `a|b`"], table.Header.Select(Flat));
        Assert.Equal([MarkdownAlignment.Left, MarkdownAlignment.Right], table.Alignments);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["y | z", ""], table.Rows[1].Select(Flat));
        Assert.Equal("Après", Flat(((MarkdownParagraph)blocks[2]).Inlines));
    }
}
