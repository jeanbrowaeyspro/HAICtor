using HAICtor.Chat;

namespace HAICtor.Tests;

/// <summary>Coloration syntaxique des blocs de code.</summary>
public sealed class CodeHighlighterTests
{
    private static string? KeyOf(List<List<CodeToken>> lines, int line, string text) =>
        lines[line].First(token => token.Text.Contains(text)).BrushKey;

    [Fact]
    public void CSharp_ColorsKeywordsStringsCommentsAndNumbers()
    {
        var lines = CodeHighlighter.Highlight("csharp", "if (count > 0) // essai\n    Show(\"texte\", 42);")!;

        Assert.Equal(2, lines.Count);
        Assert.Equal("HaictorCodeKeywordBrush", KeyOf(lines, 0, "if"));
        Assert.Equal("HaictorCodeCommentBrush", KeyOf(lines, 0, "essai"));
        Assert.Equal("HaictorCodeFunctionBrush", KeyOf(lines, 1, "Show"));
        Assert.Equal("HaictorCodeStringBrush", KeyOf(lines, 1, "texte"));
        Assert.Equal("HaictorCodeNumberBrush", KeyOf(lines, 1, "42"));
        Assert.Equal("    Show(\"texte\", 42);", string.Concat(lines[1].Select(token => token.Text)));
    }

    [Fact]
    public void StructuredText_UsesOwnDefinition()
    {
        var lines = CodeHighlighter.Highlight("st", "IF bDepart THEN (* départ *)\n    tAttente := T#5S;\n    nVal : INT := 16#FF;\nEND_IF")!;

        Assert.Equal("HaictorCodeKeywordBrush", KeyOf(lines, 0, "IF"));
        Assert.Null(KeyOf(lines, 0, "bDepart"));
        Assert.Equal("HaictorCodeCommentBrush", KeyOf(lines, 0, "départ"));
        Assert.Equal("HaictorCodeNumberBrush", KeyOf(lines, 1, "T#5S"));
        Assert.Equal("HaictorCodeTypeBrush", KeyOf(lines, 2, "INT"));
        Assert.Equal("HaictorCodeNumberBrush", KeyOf(lines, 2, "16#FF"));
        Assert.Equal("HaictorCodeKeywordBrush", KeyOf(lines, 3, "END_IF"));
    }

    [Fact]
    public void Bash_ColorsVariablesOptionsAndComments()
    {
        var lines = CodeHighlighter.Highlight("bash", "for f in $FILES; do git add --all \"$f\"; done # fin")!;

        Assert.Equal("HaictorCodeKeywordBrush", KeyOf(lines, 0, "for"));
        Assert.Equal("HaictorCodeVariableBrush", KeyOf(lines, 0, "$FILES"));
        Assert.Equal("HaictorCodeAttributeBrush", KeyOf(lines, 0, "--all"));
        Assert.Equal("HaictorCodeCommentBrush", KeyOf(lines, 0, "fin"));
    }

    [Fact]
    public void Yaml_ColorsKeysAndValues()
    {
        var lines = CodeHighlighter.Highlight("yaml", "Name: Moteur # commentaire\nValue: 12\nTexte: \"abc\"")!;

        Assert.Equal("HaictorCodeAttributeBrush", KeyOf(lines, 0, "Name"));
        Assert.Equal("HaictorCodeCommentBrush", KeyOf(lines, 0, "commentaire"));
        Assert.Equal("HaictorCodeNumberBrush", KeyOf(lines, 1, "12"));
        Assert.Equal("HaictorCodeStringBrush", KeyOf(lines, 2, "abc"));
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("json")]
    [InlineData("python")]
    [InlineData("powershell")]
    [InlineData("diff")]
    public void KnownLanguages_AreColored(string language)
    {
        var lines = CodeHighlighter.Highlight(language, "<a b=\"1\">\n{\"k\": 2}\nimport os\n$x = 3\n+ ajout")!;

        Assert.Contains(lines.SelectMany(line => line), token => token.BrushKey is not null);
    }

    [Fact]
    public void UnknownLanguage_IsNotColored()
    {
        Assert.Null(CodeHighlighter.Highlight("", "echo a"));
        Assert.Null(CodeHighlighter.Highlight("cobol", "MOVE A TO B"));
    }
}
