using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HAICtor.Core.Json;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Codex;

/// <summary>Appel d'outil de Codex sous le nom et les paramètres de l'outil équivalent de Claude Code.</summary>
public sealed record CodexTool(string Name, JsonObject Input)
{
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string InputJson => Input.ToJsonString(Readable);

    public string Summary => ToolSummary.Of(InputJson);
}

/// <summary>Lecture des éléments d'un fil Codex (ThreadItem) : outils, résultats, messages de l'utilisateur.</summary>
public static partial class CodexItems
{
    private const string Shell = "PowerShell";

    /// <summary>
    /// Outils appelés par un élément, avec les noms que le chat connaît ; un par fichier pour une modification, vide pour
    /// un élément qui n'appelle pas d'outil.
    /// </summary>
    public static IReadOnlyList<CodexTool> Tools(JsonElement item) => JsonText.Text(item, "type") switch
    {
        "commandExecution" => [Command(item)],
        "fileChange" => [.. Elements(item, "changes").Select(FileChange)],
        "mcpToolCall" => [new($"mcp__{JsonText.Text(item, "server")}__{JsonText.Text(item, "tool")}", Arguments(item))],
        "dynamicToolCall" => [new(JsonText.Text(item, "tool") ?? "Tool", Arguments(item))],
        "collabAgentToolCall" when JsonText.Text(item, "prompt") is { Length: > 0 } prompt =>
            [new("Agent", new JsonObject { ["description"] = FirstLine(prompt), ["prompt"] = prompt })],
        "webSearch" => [new("WebSearch", new JsonObject { ["query"] = JsonText.Text(item, "query") ?? "" })],
        "imageView" => [new("Read", new JsonObject { ["file_path"] = JsonText.Text(item, "path") ?? "" })],
        _ => [],
    };

    /// <summary>L'outil a échoué, ou a été refusé.</summary>
    public static bool Failed(JsonElement item) =>
        JsonText.Text(item, "status") is "failed" or "declined"
        || (item.TryGetProperty("exitCode", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() != 0);

    /// <summary>Texte rendu par l'outil, vide s'il n'en rend pas.</summary>
    public static string Output(JsonElement item)
    {
        if (JsonText.Text(item, "aggregatedOutput") is { } output)
            return output;
        if (item.TryGetProperty("error", out var error) && JsonText.Text(error, "message") is { } message)
            return message;
        var content = item.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            ? Elements(result, "content")
            : Elements(item, "contentItems");
        return string.Join("\n", content.Select(part => JsonText.Text(part, "text")).Where(text => !string.IsNullOrEmpty(text)));
    }

    /// <summary>
    /// Message de l'utilisateur : son texte et les images jointes. Un skill choisi dans la saisie est rendu comme il a été
    /// tapé ("/nom"), une demande dictée pendant une conversation vocale sans son enveloppe.
    /// </summary>
    public static (string Text, IReadOnlyList<string> Images) UserMessage(JsonElement item)
    {
        var parts = Elements(item, "content").ToList();
        var text = string.Join("\n", parts.Where(part => JsonText.Text(part, "type") == "text").Select(part => JsonText.Text(part, "text")));
        if (Delegation().Match(text) is { Success: true } spoken)
            text = System.Net.WebUtility.HtmlDecode(spoken.Groups[1].Value).Trim();
        foreach (var skill in parts.Where(part => JsonText.Text(part, "type") == "skill").Select(part => JsonText.Text(part, "name")))
        {
            if (text.StartsWith("$" + skill, StringComparison.Ordinal))
                text = "/" + text[1..];
        }
        return (text, [.. parts.Where(part => JsonText.Text(part, "type") == "localImage")
            .Select(part => JsonText.Text(part, "path")).OfType<string>()]);
    }

    /// <summary>Demande lancée par la voix pendant une conversation vocale.</summary>
    public static bool IsSpoken(JsonElement item) =>
        Elements(item, "content").Any(part => JsonText.Text(part, "text") is { } text && Delegation().IsMatch(text));

    /// <summary>Commande sans l'appel de l'interpréteur qui l'enveloppe (powershell.exe -Command '...').</summary>
    public static string Unwrap(string command)
    {
        if (Wrapper().Match(command) is not { Success: true } match)
            return command;
        var inner = match.Groups[1].Value.Trim();
        if (inner.Length < 2 || inner[0] != inner[^1] || inner[0] is not ('\'' or '"'))
            return inner;
        var quote = inner[0].ToString();
        return inner[1..^1].Replace(quote == "'" ? "''" : "\\\"", quote);
    }

    /// <summary>Éléments d'une liste, vide si la propriété manque.</summary>
    internal static IEnumerable<JsonElement> Elements(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
            : [];

    private static CodexTool Command(JsonElement item)
    {
        var actions = Elements(item, "commandActions").ToList();
        if (actions is [var action])
        {
            var path = JsonText.Text(action, "path");
            switch (JsonText.Text(action, "type"))
            {
                case "read" when path is { Length: > 0 }:
                    return new("Read", new JsonObject { ["file_path"] = path });
                case "listFiles":
                    return new("Glob", new JsonObject { ["pattern"] = path ?? "." });
                case "search" when JsonText.Text(action, "query") is { Length: > 0 } query:
                    var input = new JsonObject { ["pattern"] = query };
                    if (path is { Length: > 0 })
                        input["path"] = path;
                    return new("Grep", input);
            }
        }
        return new(Shell, new JsonObject { ["command"] = Unwrap(JsonText.Text(item, "command") ?? "") });
    }

    private static CodexTool FileChange(JsonElement change)
    {
        var added = change.TryGetProperty("kind", out var kind) && (JsonText.Text(kind, "type")
            ?? (kind.ValueKind == JsonValueKind.String ? kind.GetString() : null)) == "add";
        return new(added ? "Write" : "Edit", new JsonObject { ["file_path"] = JsonText.Text(change, "path") ?? "" });
    }

    private static JsonObject Arguments(JsonElement item) =>
        item.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Object
            ? JsonObject.Create(arguments)!
            : [];

    private static string FirstLine(string text) => text.Trim().Split('\n')[0].Trim();

    [GeneratedRegex(@"^(?:""[^""]*(?:powershell|pwsh|cmd|bash)(?:\.exe)?""|\S*(?:powershell|pwsh|cmd|bash)(?:\.exe)?)\s+(?:-(?!l?c\b|command\b)\S+\s+)*(?:-command|-l?c|/c)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Wrapper();

    [GeneratedRegex(@"<realtime_delegation>.*?<input>(.*?)</input>.*</realtime_delegation>", RegexOptions.Singleline)]
    private static partial Regex Delegation();
}
