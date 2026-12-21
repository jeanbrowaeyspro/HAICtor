using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Chat;
using HAICtor.Core.Json;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Acp;

/// <summary>Jetons d'une session ACP (usage_update) : contexte occupé, taille de la fenêtre, total de la session.</summary>
public sealed record AcpUsage(long Used, long Size, long TotalTokens)
{
    /// <summary>Remplissage du contexte en %, null si la taille est inconnue.</summary>
    public double? ContextPercent => Size > 0 ? 100.0 * Used / Size : null;
}

/// <summary>Commande proposée par l'agent (available_commands_update) : nom sans "/" et description.</summary>
public sealed record AcpCommand(string Name, string Description);

/// <summary>
/// Conversion des notifications session/update d'un agent ACP en éléments du fil (<see cref="TranscriptEntry"/>),
/// les mêmes que ceux lus dans le .jsonl de Claude Code. Les morceaux d'un même message (texte, réflexion) sont
/// réunis : un élément n'est rendu qu'une fois complet, au début d'un autre message, d'un appel d'outil ou à la fin
/// du tour (<see cref="Flush"/>). Les appels d'outils prennent les noms et paramètres de Claude Code (Bash,
/// Write, file_path...) pour avoir les mêmes étapes dans le fil.
/// </summary>
public sealed class AcpTranscript(TimeProvider? clock = null, string? imageDirectory = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly string? _imageDirectory = imageDirectory;
    private readonly List<TranscriptEntry> _ready = [];
    private readonly HashSet<string> _endedTools = [];
    private readonly StringBuilder _text = new();
    private readonly List<string> _openAttachments = [];
    private TranscriptEntryKind? _openKind;
    private string? _openMessage;
    private DateTimeOffset _openTime;

    /// <summary>Dernier usage reçu, null avant le premier.</summary>
    public AcpUsage? Usage { get; private set; }

    /// <summary>Titre donné par l'agent (session_info_update), null tant qu'il n'en a pas donné.</summary>
    public string? Title { get; private set; }

    /// <summary>Commandes et skills proposés par l'agent.</summary>
    public IReadOnlyList<AcpCommand> Commands { get; private set; } = [];

    /// <summary>Usage changé.</summary>
    public event EventHandler? UsageChanged;

    /// <summary>Titre changé.</summary>
    public event EventHandler? TitleChanged;

    /// <summary>Liste des commandes changée.</summary>
    public event EventHandler? CommandsChanged;

    /// <summary>Message envoyé par HAICtor (l'agent ne le renvoie pas pendant le tour).</summary>
    public void AddPrompt(string text)
    {
        Flush();
        AddUserText(_clock.GetUtcNow(), text);
    }

    /// <summary>Notice (commande locale, erreur, connexion) ajoutée au fil.</summary>
    public void AddNotice(string title, string text)
    {
        Flush();
        _ready.Add(new TranscriptEntry(TranscriptEntryKind.Notice, _clock.GetUtcNow(), title, text));
    }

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
                SetUsage(update);
                break;
            case "session_info_update" when JsonText.Text(update, "title") is { Length: > 0 } title && title != Title:
                Title = title;
                TitleChanged?.Invoke(this, EventArgs.Empty);
                break;
            case "available_commands_update":
                SetCommands(update);
                break;
        }
    }

    /// <summary>Vide le fil en attente, avant que l'agent ne le rejoue en entier.</summary>
    public void Reset()
    {
        _ready.Clear();
        _endedTools.Clear();
        _text.Clear();
        _openAttachments.Clear();
        _openKind = null;
        _openMessage = null;
    }

    /// <summary>Termine le message en cours (fin de tour).</summary>
    public void Flush()
    {
        if (_openKind == TranscriptEntryKind.Prompt && (_text.Length > 0 || _openAttachments.Count > 0))
            AddUserText(_openTime, _text.ToString(), _openAttachments);
        else if (_openKind is { } kind && _text.Length > 0)
            _ready.Add(new TranscriptEntry(kind, _openTime, null, kind == TranscriptEntryKind.Thinking ? _text.ToString().Trim() : _text.ToString()));
        _openKind = null;
        _openMessage = null;
        _text.Clear();
        _openAttachments.Clear();
    }

    /// <summary>Message de l'utilisateur ; un texte de reprise (changement d'agent) devient le résumé puis le message.</summary>
    private void AddUserText(DateTimeOffset time, string text, IReadOnlyList<string>? attachments = null)
    {
        if (attachments is { Count: > 0 })
            text = ChatMessage.Compose(text.TrimEnd(), attachments);
        if (TranscriptEntries.ResumeEntries(time, text) is { } resumed)
            _ready.AddRange(resumed);
        else
            _ready.Add(new TranscriptEntry(TranscriptEntryKind.Prompt, time, null, text));
    }

    /// <summary>Éléments complets depuis le dernier appel, à donner au fil.</summary>
    public IReadOnlyList<TranscriptEntry> TakeReady()
    {
        if (_ready.Count == 0)
            return [];
        var ready = _ready.ToArray();
        _ready.Clear();
        return ready;
    }

    private void AddChunk(TranscriptEntryKind kind, JsonElement update)
    {
        var message = JsonText.Text(update, "messageId");
        if (_openKind != kind || message is null || message != _openMessage)
        {
            Flush();
            _openKind = kind;
            _openMessage = message;
            _openTime = _clock.GetUtcNow();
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
        var entry = new TranscriptEntry(TranscriptEntryKind.ToolUse, _clock.GetUtcNow(), tool, input)
        {
            ToolUseId = id,
            Input = input,
            Summary = ToolSummary.Of(tool, input) is { Length: > 0 } summary ? summary : JsonText.Text(update, "title") ?? "",
        };
        _ready.Add(entry);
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
        _ready.Add(new TranscriptEntry(kind, _clock.GetUtcNow(), null, ResultText(update)) { ToolUseId = id });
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

    private void SetUsage(JsonElement update)
    {
        var used = TranscriptJson.Number(update, "used");
        var size = TranscriptJson.Number(update, "size");
        var total = update.TryGetProperty("_meta", out var meta) ? TranscriptJson.Number(meta, "totalTokens") : 0;
        var usage = new AcpUsage(used, size, total);
        if (usage == Usage)
            return;
        Usage = usage;
        UsageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetCommands(JsonElement update)
    {
        if (!update.TryGetProperty("availableCommands", out var list) || list.ValueKind != JsonValueKind.Array)
            return;
        Commands = list.EnumerateArray()
            .Where(command => JsonText.Text(command, "name") is { Length: > 0 })
            .Select(command => new AcpCommand(JsonText.Text(command, "name")!, JsonText.Text(command, "description") ?? ""))
            .ToArray();
        CommandsChanged?.Invoke(this, EventArgs.Empty);
    }
}
