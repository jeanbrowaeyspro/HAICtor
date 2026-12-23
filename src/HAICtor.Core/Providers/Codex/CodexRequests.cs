using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Chat;
using HAICtor.Core.Json;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Codex;

/// <summary>
/// Demande de Codex mise au format des cartes du chat, avec la façon d'écrire sa réponse.
/// </summary>
/// <param name="Tool">Outil montré sur la carte.</param>
/// <param name="CanAlways">Codex accepte une autorisation gardée au-delà de la session.</param>
/// <param name="Reply">Réponse à envoyer pour un choix de l'utilisateur.</param>
/// <param name="Page">Page à ouvrir si l'utilisateur accepte.</param>
public sealed record CodexAsk(CodexTool Tool, bool CanAlways, Func<PermissionAnswer, JsonNode> Reply, string? Page = null)
{
    /// <summary>Réponse quand la demande tombe (tour arrêté, session fermée).</summary>
    public JsonNode Dropped => Reply(ChatQuestionItem.Declined);
}

/// <summary>Demandes de codex app-server : autorisations, questions de l'agent et demandes d'un serveur MCP.</summary>
public static class CodexRequests
{
    private static readonly PermissionChoice[] Kept = [PermissionChoice.AllowSession, PermissionChoice.AllowAlways];

    /// <summary>Demande lue, null si HAICtor ne sait pas y répondre.</summary>
    /// <param name="toolsOf">Outils d'un élément du fil déjà annoncé.</param>
    public static CodexAsk? Read(RpcRequest request, Func<string, IReadOnlyList<CodexTool>> toolsOf) => request.Method switch
    {
        "item/commandExecution/requestApproval" => Command(request.Parameters, toolsOf),
        "item/fileChange/requestApproval" => FileChange(request.Parameters, toolsOf),
        "item/permissions/requestApproval" => Permissions(request.Parameters),
        "item/tool/requestUserInput" => Questions(request.Parameters),
        "mcpServer/elicitation/request" => Elicitation(request.Parameters),
        _ => null,
    };

    private static CodexAsk Command(JsonElement parameters, Func<string, IReadOnlyList<CodexTool>> toolsOf)
    {
        var tool = JsonText.Text(parameters, "command") is { Length: > 0 } command
            ? new CodexTool("PowerShell", new JsonObject { ["command"] = CodexItems.Unwrap(command) })
            : Announced(parameters, toolsOf) ?? new CodexTool("PowerShell", []);
        if (tool.Name == "PowerShell" && JsonText.Text(parameters, "reason") is { Length: > 0 } reason)
            tool = tool with { Input = With(tool.Input, "description", reason) };
        var rule = parameters.TryGetProperty("proposedExecpolicyAmendment", out var amendment) && amendment.ValueKind == JsonValueKind.Array
            ? amendment.GetRawText()
            : null;
        return new CodexAsk(tool, rule is not null, answer => Decision(answer.Choice == PermissionChoice.AllowAlways && rule is not null
            ? new JsonObject { ["acceptWithExecpolicyAmendment"] = new JsonObject { ["execpolicy_amendment"] = JsonNode.Parse(rule) } }
            : Word(answer)));
    }

    private static CodexAsk FileChange(JsonElement parameters, Func<string, IReadOnlyList<CodexTool>> toolsOf)
    {
        var files = toolsOf(JsonText.Text(parameters, "itemId") ?? "");
        var tool = files switch
        {
            [] => new CodexTool("Edit", new JsonObject { ["file_path"] = JsonText.Text(parameters, "grantRoot") ?? "" }),
            [var only] => only with { Input = (JsonObject)only.Input.DeepClone() },
            _ => new CodexTool("Edit", new JsonObject
            {
                ["file_path"] = string.Join(", ", files.Select(file => (string?)file.Input["file_path"])),
            }),
        };
        return new CodexAsk(tool, false, answer => Decision(Word(answer)));
    }

    /// <summary>Droits demandés en plus de ceux du mode : accordés tels quels, pour le tour ou pour la session.</summary>
    private static CodexAsk Permissions(JsonElement parameters)
    {
        var granted = new JsonObject();
        if (parameters.TryGetProperty("permissions", out var wanted) && wanted.ValueKind == JsonValueKind.Object)
        {
            foreach (var right in wanted.EnumerateObject().Where(right => right.Value.ValueKind == JsonValueKind.Object))
                granted[right.Name] = JsonNode.Parse(right.Value.GetRawText());
        }
        var input = new JsonObject
        {
            ["description"] = JsonText.Text(parameters, "reason") ?? granted.ToJsonString(),
            ["permissions"] = granted.DeepClone(),
        };
        return new CodexAsk(new CodexTool("Codex", input), false, answer => new JsonObject
        {
            ["permissions"] = answer.Choice == PermissionChoice.Deny ? new JsonObject() : granted.DeepClone(),
            ["scope"] = Kept.Contains(answer.Choice) ? "session" : "turn",
        });
    }

    private static CodexAsk Questions(JsonElement parameters)
    {
        var questions = CodexItems.Elements(parameters, "questions").Select(question => (
            Id: JsonText.Text(question, "id") ?? "",
            Card: Question(JsonText.Text(question, "header") ?? "", JsonText.Text(question, "question") ?? "",
                CodexItems.Elements(question, "options").Select(option => (JsonText.Text(option, "label") ?? "", JsonText.Text(option, "description") ?? ""))))).ToList();
        return new CodexAsk(Ask(questions.Select(question => question.Card)), false, answer =>
        {
            var chosen = Answers(answer);
            var given = new JsonObject();
            foreach (var (id, card) in questions)
            {
                // Message tapé à la place des réponses : il répond à la première question.
                var text = answer.Choice == PermissionChoice.Deny
                    ? given.Count == 0 && !answer.Interrupt ? answer.Message : null
                    : (string?)chosen?[(string)card["question"]!];
                given[id] = new JsonObject { ["answers"] = string.IsNullOrEmpty(text) ? new JsonArray() : new JsonArray(text) };
            }
            return new JsonObject { ["answers"] = given };
        });
    }

    /// <summary>
    /// Demande d'un serveur MCP : page à ouvrir, simple accord, ou quelques valeurs à donner (alors posées en questions).
    /// </summary>
    private static CodexAsk? Elicitation(JsonElement parameters)
    {
        var message = JsonText.Text(parameters, "message") ?? "";
        var tool = new CodexTool($"mcp__{JsonText.Text(parameters, "serverName")}__request", new JsonObject { ["description"] = message });
        switch (JsonText.Text(parameters, "mode"))
        {
            case "url" when JsonText.Text(parameters, "url") is { } page:
                return new CodexAsk(tool with { Input = With(tool.Input, "url", page) }, false, answer => Accepted(answer, null), page);
            case "form" or "openai/form" or "openaiForm" when parameters.TryGetProperty("requestedSchema", out var schema):
                var fields = Fields(schema);
                if (fields is null)
                    return null;
                if (fields.Count > 0)
                    return new CodexAsk(Ask(fields.Select(field => field.Card)), false, answer => Accepted(answer, Content(fields, answer)));
                var kept = Persistence(parameters);
                return new CodexAsk(tool, kept.Contains("always"), answer => Accepted(answer, new JsonObject(), answer.Choice switch
                {
                    PermissionChoice.AllowAlways when kept.Contains("always") => "always",
                    PermissionChoice.AllowAlways or PermissionChoice.AllowSession when kept.Contains("session") => "session",
                    _ => null,
                }));
            default:
                return null;
        }
    }

    private static JsonObject Accepted(PermissionAnswer answer, JsonNode? content, string? persist = null) => answer.Choice == PermissionChoice.Deny
        ? new JsonObject { ["action"] = answer.Interrupt ? "cancel" : "decline", ["content"] = null, ["_meta"] = null }
        : new JsonObject
        {
            ["action"] = "accept",
            ["content"] = content,
            ["_meta"] = persist is null ? null : new JsonObject { ["persist"] = persist },
        };

    /// <summary>Durées d'autorisation proposées par Codex pour un outil MCP ("session", "always").</summary>
    private static List<string> Persistence(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("_meta", out var meta) || meta.ValueKind != JsonValueKind.Object || !meta.TryGetProperty("persist", out var persist))
            return [];
        return persist.ValueKind == JsonValueKind.String
            ? [persist.GetString()!]
            : [.. CodexItems.Elements(meta, "persist").Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()!)];
    }

    /// <summary>Champ d'un formulaire MCP : sa question, son type et les valeurs derrière les libellés proposés.</summary>
    private sealed record Field(string Name, string Type, JsonObject Card, IReadOnlyDictionary<string, string> Values);

    /// <summary>Champs obligatoires d'un formulaire, null si l'un d'eux n'est pas une valeur simple.</summary>
    private static List<Field>? Fields(JsonElement schema)
    {
        List<Field> fields = [];
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return fields;
        var required = CodexItems.Elements(schema, "required").Select(name => name.GetString()).ToHashSet();
        foreach (var property in properties.EnumerateObject().Where(property => required.Contains(property.Name)))
        {
            var type = JsonText.Text(property.Value, "type") ?? "string";
            if (type is not ("string" or "boolean" or "number" or "integer"))
                return null;
            var values = type == "boolean"
                ? new Dictionary<string, string> { ["Yes"] = "true", ["No"] = "false" }
                : Choices(property.Value);
            var title = JsonText.Text(property.Value, "title") ?? property.Name;
            fields.Add(new Field(property.Name, type,
                Question(title, JsonText.Text(property.Value, "description") ?? title, values.Keys.Select(label => (label, ""))), values));
        }
        return fields;
    }

    private static Dictionary<string, string> Choices(JsonElement property)
    {
        var values = new Dictionary<string, string>();
        foreach (var value in CodexItems.Elements(property, "enum").Where(value => value.ValueKind == JsonValueKind.String))
            values[value.GetString()!] = value.GetString()!;
        foreach (var option in CodexItems.Elements(property, "oneOf"))
        {
            if (JsonText.Text(option, "const") is { } value)
                values[JsonText.Text(option, "title") ?? value] = value;
        }
        return values;
    }

    private static JsonObject? Content(List<Field> fields, PermissionAnswer answer)
    {
        if (Answers(answer) is not { } chosen)
            return null;
        var content = new JsonObject();
        foreach (var field in fields)
        {
            var text = (string?)chosen[(string)field.Card["question"]!] ?? "";
            text = field.Values.GetValueOrDefault(text, text);
            content[field.Name] = field.Type switch
            {
                "boolean" => text == "true",
                "integer" or "number" when double.TryParse(text.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var number) =>
                    field.Type == "integer" ? (long)number : number,
                _ => text,
            };
        }
        return content;
    }

    private static CodexTool Ask(IEnumerable<JsonObject> questions) =>
        new(QuestionTools.Ask, new JsonObject { ["questions"] = new JsonArray([.. questions]) });

    private static JsonObject Question(string header, string text, IEnumerable<(string Label, string Description)> options)
    {
        var choices = new JsonArray([.. options.Where(option => option.Label.Length > 0)
            .Select(option => new JsonObject { ["label"] = option.Label, ["description"] = option.Description })]);
        return new JsonObject
        {
            ["header"] = header,
            ["question"] = text,
            ["options"] = choices,
            ["multiSelect"] = false,
            [QuestionRequest.FreeText] = choices.Count == 0,
        };
    }

    /// <summary>Réponses de la carte : texte de la question vers réponse.</summary>
    private static JsonObject? Answers(PermissionAnswer answer) =>
        answer.InputJson is { } json ? JsonNode.Parse(json)?["answers"] as JsonObject : null;

    /// <summary>Résultat de la question pour le fil : réponses données, ou message tapé à leur place.</summary>
    public static TranscriptEntry Result(RelayPermission request, PermissionAnswer answer, DateTimeOffset time)
    {
        var denied = answer.Choice == PermissionChoice.Deny;
        var questions = QuestionRequest.Read(request.Tool, request.InputJson)?.Questions ?? [];
        var chosen = Answers(answer);
        return new TranscriptEntry(denied ? TranscriptEntryKind.ToolError : TranscriptEntryKind.ToolResult, time, request.Tool, answer.Message ?? "")
        {
            ToolUseId = request.Id,
            Answers = denied ? [] : [.. questions.Select(question => new QuestionAnswer(question.Header, (string?)chosen?[question.Text] ?? ""))],
        };
    }

    private static CodexTool? Announced(JsonElement parameters, Func<string, IReadOnlyList<CodexTool>> toolsOf) =>
        toolsOf(JsonText.Text(parameters, "itemId") ?? "").FirstOrDefault();

    private static JsonObject With(JsonObject input, string name, string value)
    {
        var copy = (JsonObject)input.DeepClone();
        copy[name] = value;
        return copy;
    }

    private static JsonObject Decision(JsonNode decision) => new() { ["decision"] = decision };

    private static JsonNode Word(PermissionAnswer answer) => answer switch
    {
        { Choice: PermissionChoice.Allow } => "accept",
        { Choice: PermissionChoice.AllowSession or PermissionChoice.AllowAlways } => "acceptForSession",
        { Interrupt: true } => "cancel",
        _ => "decline",
    };
}
