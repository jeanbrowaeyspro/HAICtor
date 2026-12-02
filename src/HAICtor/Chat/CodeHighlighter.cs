using System.Xml;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace HAICtor.Chat;

/// <summary>Morceau d'une ligne de code et clé de la brosse du thème qui le colore (null : couleur du texte).</summary>
internal readonly record struct CodeToken(string Text, string? BrushKey);

/// <summary>
/// Coloration syntaxique des blocs de code par le moteur d'AvalonEdit, sans son éditeur. Les couleurs de ses définitions
/// (faites pour un fond clair) sont remplacées par les brosses du thème, choisies d'après le nom de chaque couleur. Les
/// définitions ST, Bash et YAML viennent des ressources de HAICtor.
/// </summary>
internal static class CodeHighlighter
{
    /// <summary>Au-delà, le code reste sans couleur : un très gros bloc ne doit pas ralentir l'affichage.</summary>
    private const int MaxLength = 200_000;

    private static readonly Dictionary<string, string> Definitions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["csharp"] = "C#", ["cs"] = "C#", ["c#"] = "C#",
        ["xml"] = "XML", ["xaml"] = "XML", ["xsd"] = "XML", ["svg"] = "XML", ["csproj"] = "XML", ["xshd"] = "XML",
        ["html"] = "HTML", ["htm"] = "HTML",
        ["javascript"] = "JavaScript", ["js"] = "JavaScript", ["jsx"] = "JavaScript",
        ["typescript"] = "JavaScript", ["ts"] = "JavaScript", ["tsx"] = "JavaScript",
        ["json"] = "Json", ["jsonc"] = "Json", ["jsonl"] = "Json",
        ["python"] = "Python", ["py"] = "Python",
        ["powershell"] = "PowerShell", ["ps1"] = "PowerShell", ["ps"] = "PowerShell", ["pwsh"] = "PowerShell",
        ["sql"] = "TSQL", ["tsql"] = "TSQL",
        ["cpp"] = "C++", ["c++"] = "C++", ["c"] = "C++", ["h"] = "C++", ["hpp"] = "C++",
        ["java"] = "Java", ["php"] = "PHP", ["css"] = "CSS", ["vb"] = "VB", ["vbnet"] = "VB",
        ["diff"] = "Patch", ["patch"] = "Patch",
        ["markdown"] = "MarkDown", ["md"] = "MarkDown",
        ["st"] = "ST", ["iecst"] = "ST", ["iec-st"] = "ST", ["structured-text"] = "ST", ["scl"] = "ST", ["pascal"] = "ST",
        ["bash"] = "Bash", ["sh"] = "Bash", ["shell"] = "Bash", ["zsh"] = "Bash", ["console"] = "Bash",
        ["yaml"] = "YAML", ["yml"] = "YAML",
    };

    private static readonly string[] OwnDefinitions = ["ST", "Bash", "YAML"];

    private static readonly Lazy<HighlightingManager> Manager = new(CreateManager);

    private static HighlightingManager CreateManager()
    {
        var manager = HighlightingManager.Instance;
        foreach (var name in OwnDefinitions)
        {
            using var stream = typeof(CodeHighlighter).Assembly.GetManifestResourceStream($"HAICtor.Highlighting.{name}.xshd")!;
            using var reader = XmlReader.Create(stream);
            manager.RegisterHighlighting(name, [], HighlightingLoader.Load(reader, manager));
        }
        return manager;
    }

    /// <summary>Lignes du code découpées en morceaux colorés ; null si le langage n'est pas connu.</summary>
    public static List<List<CodeToken>>? Highlight(string language, string code)
    {
        if (code.Length > MaxLength || !Definitions.TryGetValue(language.Trim(), out var name)
            || Manager.Value.GetDefinition(name) is not { } definition)
            return null;

        var document = new TextDocument(code);
        var highlighter = new DocumentHighlighter(document, definition);
        var lines = new List<List<CodeToken>>(document.LineCount);
        foreach (var line in document.Lines)
        {
            // Sections imbriquées dans l'ordre de leur début, la plus intérieure en dernier : elle l'emporte.
            var keys = new string?[line.Length];
            foreach (var section in highlighter.HighlightLine(line.LineNumber).Sections)
            {
                if (section.Color?.Name is not { } colorName)
                    continue;
                var key = BrushKey(colorName);
                var start = section.Offset - line.Offset;
                for (var i = Math.Max(0, start); i < Math.Min(line.Length, start + section.Length); i++)
                    keys[i] = key;
            }
            lines.Add(Tokens(document.GetText(line), keys));
        }
        return lines;
    }

    private static List<CodeToken> Tokens(string text, string?[] keys)
    {
        var tokens = new List<CodeToken>();
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i < text.Length && keys[i] == keys[start])
                continue;
            tokens.Add(new CodeToken(text[start..i], keys[start]));
            start = i;
        }
        return tokens;
    }

    private static readonly string[] PlainColors = ["Punctuation", "Operators", "CurlyBraces", "Colon", "Slash", "Assignment", "UnchangedText"];

    /// <summary>Brosse du thème d'une couleur d'AvalonEdit, d'après son nom (Comment, NumberLiteral, MethodCall…).</summary>
    internal static string? BrushKey(string colorName)
    {
        bool Has(params string[] parts) => parts.Any(part => colorName.Contains(part, StringComparison.OrdinalIgnoreCase));

        if (PlainColors.Contains(colorName, StringComparer.OrdinalIgnoreCase))
            return null;
        if (colorName.Equals("AddedText", StringComparison.OrdinalIgnoreCase))
            return "HaictorDiffAddedTextBrush";
        if (colorName.Equals("RemovedText", StringComparison.OrdinalIgnoreCase))
            return "HaictorDiffRemovedTextBrush";
        if (Has("Comment", "DocTags"))
            return "HaictorCodeCommentBrush";
        if (Has("String", "Char", "Regex", "CData", "AttributeValue") || colorName is "Code" or "Value")
            return "HaictorCodeStringBrush";
        if (Has("Number", "Digits", "Literal", "Bool", "Null", "TrueFalse", "Constant", "Entity"))
            return "HaictorCodeNumberBrush";
        if (Has("Method", "Function", "Command"))
            return "HaictorCodeFunctionBrush";
        if (Has("Type", "Void"))
            return "HaictorCodeTypeBrush";
        if (Has("Variable"))
            return "HaictorCodeVariableBrush";
        if (Has("Attribute", "Property", "FieldName"))
            return "HaictorCodeAttributeBrush";
        if (Has("Tag", "Selector", "Class"))
            return "HaictorCodeTagBrush";
        return "HaictorCodeKeywordBrush";
    }
}
