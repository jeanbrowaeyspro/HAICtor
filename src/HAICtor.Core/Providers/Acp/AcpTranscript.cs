using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Chat;
using HAICtor.Core.Json;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Acp;

/// <summary>
/// Conversion des notifications session/update d'un agent ACP en éléments du fil (<see cref="TranscriptEntry"/>),
/// les mêmes que ceux lus dans le .jsonl de Claude Code. Les morceaux d'un même message (texte, réflexion) sont
/// réunis : un élément n'est rendu qu'une fois complet, au début d'un autre message, d'un appel d'outil ou à la fin
/// du tour (<see cref="Flush"/>). Les appels d'outils prennent les noms et paramètres de Claude Code (Bash,
/// Write, file_path...) pour avoir les mêmes étapes dans le fil.
/// </summary>
public sealed class AcpTranscript(TimeProvider? clock = null, string? imageDirectory = null) : AgentTranscript(clock)
{
    private readonly string? _imageDirectory = imageDirectory;
    private readonly HashSet<string> _endedTools = [];
    private readonly StringBuilder _text = new();
    private readonly List<string> _openAttachments = [];
    private TranscriptEntryKind? _openKind;
    private string? _openMessage;
    private DateTimeOffset _openTime;

    /// <summary>Paramètres d'une notification session/update.</summary>
    public void Apply(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("update", out var update)
            || update.ValueKind != JsonValueKind.Object)
            return;
        switch (JsonText.Text(update, "sessionUpdate"))
        {
            case "user_message_chunk":
                AddChunk(TranscriptEntryKind.Prompt, update);
                break;
            case "agent_message_chunk":
                AddChunk(TranscriptEntryKind.Text, update);
                break;
            case "agent_thought_chunk":
                AddChunk(TranscriptEntryKind.Thinking, update);
                break;
            case "tool_call":
                AddToolCall(update);
                break;
            case "tool_call_update":
                AddToolUpdate(update);
                break;
            case "usage_update":
                ReadUsage(update);
                break;
            case "session_info_update":
                SetTitle(JsonText.Text(update, "title"));
                break;
            case "available_commands_update":
                ReadCommands(update);
                break;
        }
    }

    public override void Reset()
    {
        base.Reset();
        _endedTools.Clear();
        _text.Clear();
        _openAttachments.Clear();
        _openKind = null;
        _openMessage = null;
    }

    public override void Flush()
    {
        if (_openKind == TranscriptEntryKind.Prompt && (_text.Length > 0 || _openAttachments.Count > 0))
            AddUserText(_openTime, _text.ToString(), _openAttachments);
        else if (_openKind is { } kind && _text.Length > 0)
            Add(new TranscriptEntry(kind, _openTime, null, kind == TranscriptEntryKind.Thinking ? _text.ToString().Trim() : _text.ToString()));
        _openKind = null;
        _openMessage = null;
        _text.Clear();
        _openAttachments.Clear();
    }

    private void AddChunk(TranscriptEntryKind kind, JsonElement update)
    {
        var message = JsonText.Text(update, "messageId");
        if (_openKind != kind || message is null || message != _openMessage)
        {
            Flush();
            _openKind = kind;
            _openMessage = message;
            _openTime = Clock.GetUtcNow();
        }
        if (update.TryGetProperty("content", out var content) && ContentText(content, kind) is { } text)
            _text.Append(text);
    }

    /// <summary>Texte d'un bloc de contenu ; une image d'un message utilisateur reçue en base64 devient sa pièce jointe.</summary>
    private string? ContentText(JsonElement content, TranscriptEntryKind kind) => JsonText.Text(content, "type") switch
    {
        "text" => JsonText.Text(content, "text"),
        "image" => kind == TranscriptEntryKind.Prompt ? ImageText(content) : "\n[image]",
        "resource" when content.TryGetProperty("resource", out var resource) => $"\n[{JsonText.Text(resource, "uri") ?? "file"}]",
        "resource_link" => $"\n[{JsonText.Text(content, "uri") ?? "file"}]",
        _ => null,
    };

    private string? ImageText(JsonElement content)
    {
        if (_imageDirectory is { } directory && JsonText.Text(content, "data") is { Length: > 0 } data)
        {
            try
            {
                var image = new ToolImage(JsonText.Text(content, "mimeType") ?? "image/png", data);
                _openAttachments.Add(image.SaveIn(directory));
                return null;
            }
            catch (Exception exception) when (exception is FormatException or IOException or UnauthorizedAccessException)
            {
            }
        }
        return "\n[image]";
    }

    private void AddToolCall(JsonElement update)
    {
        Flush();
        if (JsonText.Text(update, "toolCallId") is not { } id)
            return;
        var (tool, input) = ClaudeTool(update);
        var entry = new TranscriptEntry(TranscriptEntryKind.ToolUse, Clock.GetUtcNow(), tool, input)
        {
            ToolUseId = id,
            Input = input,
            Summary = ToolSummary.Of(input) is { Length: > 0 } summary ? summary : JsonText.Text(update, "title") ?? "",
        };
        Add(entry);
        AddToolUpdate(update);
    }

    private void AddToolUpdate(JsonElement update)
    {
        if (JsonText.Text(update, "toolCallId") is not { } id || _endedTools.Contains(id))
            return;
        var status = JsonText.Text(update, "status");
        if (status is not ("completed" or "failed"))
            return;
        Flush();
        _endedTools.Add(id);
        var kind = status == "failed" ? TranscriptEntryKind.ToolError : TranscriptEntryKind.ToolResult;
        Add(new TranscriptEntry(kind, Clock.GetUtcNow(), null, ResultText(update)) { ToolUseId = id });
    }

    /// <summary>Textes du résultat (contenu "content"), sans les diffs.</summary>
    private static string ResultText(JsonElement update)
    {
        if (!update.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return "";
        var text = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (JsonText.Text(block, "type") == "content" && block.TryGetProperty("content", out var inner)
                && JsonText.Text(inner, "text") is { } part)
                text.Append(part);
        }
        return text.ToString();
    }

    /// <summary>
    /// Nom d'outil et paramètres façon Claude Code, d'après le type ACP (execute, edit, read...) et le nom d'outil de
    /// l'agent (_meta.tool_name) : les étapes du fil et les résumés reconnaissent ainsi Bash, Write, Edit, Read...
    /// </summary>
    public static (string Tool, string Input) ClaudeTool(JsonElement update)
    {
        var raw = update.TryGetProperty("rawInput", out var rawInput) && rawInput.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(rawInput.GetRawText())!.AsObject()
            : new JsonObject();
        var name = update.TryGetProperty("_meta", out var meta) ? JsonText.Text(meta, "tool_name") : null;
        var tool = JsonText.Text(update, "kind") switch
        {
            "execute" => "Bash",
            "edit" when name?.Contains("write", StringComparison.OrdinalIgnoreCase) == true => "Write",
            "edit" or "delete" or "move" => "Edit",
            "read" => "Read",
            "search" => "Grep",
            "fetch" => "WebFetch",
            _ => name ?? JsonText.Text(update, "title") ?? "Tool",
        };
        if (tool is "Write" or "Edit" or "Read" && !raw.ContainsKey("file_path"))
        {
            var path = TakeText(raw, "filePath") ?? TakeText(raw, "path") ?? FirstLocation(update);
            if (path is not null)
                raw["file_path"] = path;
        }
        return (tool, raw.ToJsonString(new JsonSerializerOptions { Encoder = JsonText.Encoder }));
    }

    private static string? TakeText(JsonObject raw, string name) =>
        raw[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? FirstLocation(JsonElement update) =>
        update.TryGetProperty("locations", out var locations) && locations.ValueKind == JsonValueKind.Array
            && locations.GetArrayLength() > 0
            ? JsonText.Text(locations[0], "path")
            : null;

    private void ReadUsage(JsonElement update)
    {
        var meta = update.TryGetProperty("_meta", out var values) ? values : default;
        SetUsage(new AgentUsage(TranscriptJson.Number(update, "used"), TranscriptJson.Number(update, "size"),
            TranscriptJson.Number(meta, "totalTokens"), TranscriptJson.Number(meta, "completionTokens")));
    }

    private void ReadCommands(JsonElement update)
    {
        if (!update.TryGetProperty("availableCommands", out var list) || list.ValueKind != JsonValueKind.Array)
            return;
        SetCommands(list.EnumerateArray()
            .Where(command => JsonText.Text(command, "name") is { Length: > 0 })
            .Select(command => new AgentCommand(JsonText.Text(command, "name")!, JsonText.Text(command, "description") ?? "")
            {
                // Vibe préfixe ses skills par le nom de leur plugin.
                IsSkill = JsonText.Text(command, "name")!.Contains(':'),
            })
            .ToArray());
    }
}
