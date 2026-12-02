using System.Text.Json;

namespace HAICtor.Tests;

/// <summary>Lignes .jsonl synthétiques, de la forme de celles qu'écrit Claude Code (aucun contenu réel).</summary>
internal static class TranscriptLines
{
    public static readonly DateTimeOffset Start = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);

    private static string Time(int seconds) => Start.AddSeconds(seconds).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    private static string Line(object value) => JsonSerializer.Serialize(value);

    public static string Prompt(string text, int seconds = 0, bool sidechain = false, string? permissionMode = null, string? uuid = null,
        string? parentUuid = null) => Line(new
    {
        type = "user",
        isSidechain = sidechain,
        timestamp = Time(seconds),
        permissionMode,
        uuid,
        parentUuid,
        message = new { role = "user", content = text },
    });

    /// <summary>Ligne système de fin de tour de la session principale.</summary>
    public static readonly string TurnDuration = Line(new
    {
        type = "system",
        subtype = "turn_duration",
        isSidechain = false,
        timestamp = Time(30),
        durationMs = 1000,
    });

    /// <summary>Rappel du système glissé dans l'échange (isMeta), jamais affiché.</summary>
    public static string MetaPrompt(string text, int seconds = 0, bool sidechain = true) => Line(new
    {
        type = "user",
        isSidechain = sidechain,
        isMeta = true,
        timestamp = Time(seconds),
        message = new { role = "user", content = text },
    });

    /// <summary>Message tapé pendant que Claude travaillait, absorbé par la réponse en cours.</summary>
    public static string Queued(string prompt, int seconds = 0, string origin = "human") => Line(new
    {
        type = "attachment",
        timestamp = Time(seconds),
        attachment = new { type = "queued_command", prompt, commandMode = "prompt", origin = new { kind = origin } },
    });

    public static object TextBlock(string text) => new { type = "text", text };

    public static object Thinking(string text) => new { type = "thinking", thinking = text };

    public static string Assistant(string? stopReason, long inputTokens, int seconds = 0, string model = "claude-opus-5-5",
        string? requestedModel = null, bool sidechain = false, params object[] blocks) => Line(new
    {
        type = "assistant",
        isSidechain = sidechain,
        timestamp = Time(seconds),
        requestedModel,
        message = new
        {
            model,
            role = "assistant",
            stop_reason = stopReason,
            content = blocks.Length == 0 ? new object[] { new { type = "text", text = "Fait." } } : blocks,
            usage = new { input_tokens = 10, cache_creation_input_tokens = 0L, cache_read_input_tokens = inputTokens - 10, output_tokens = 50 },
        },
    });

    public static object ToolUse(string id, string name, object input) => new { type = "tool_use", id, name, input };

    public static string ToolResult(string id, object? toolUseResult = null, int seconds = 0, bool isError = false, string text = "ok", object[]? blocks = null,
        bool sidechain = false) => Line(new
    {
        type = "user",
        isSidechain = sidechain,
        timestamp = Time(seconds),
        toolUseResult,
        message = new
        {
            role = "user",
            content = new object[] { new { type = "tool_result", tool_use_id = id, is_error = isError, content = (object?)blocks ?? text } },
        },
    });

    /// <summary>Titre donné par l'utilisateur (/rename ou application Claude).</summary>
    public static string CustomTitle(string customTitle) => Line(new { type = "custom-title", customTitle, sessionId = Guid.Empty });

    /// <summary>Titre trouvé par Claude.</summary>
    public static string AiTitle(string aiTitle) => Line(new { type = "ai-title", aiTitle, sessionId = Guid.Empty });

    /// <summary>Fin d'un sous-agent lancé en arrière-plan.</summary>
    public static string Notification(string agentId, string status, int seconds) =>
        QueueOperation("enqueue", $"<task-notification><task-id>{agentId}</task-id><tool-use-id>t</tool-use-id><status>{status}</status></task-notification>", seconds);

    /// <summary>Opération sur la file d'attente des messages de Claude Code (enqueue, dequeue, remove, popAll...).</summary>
    public static string QueueOperation(string operation, string? content, int seconds, string? reason = null) =>
        Line(new { type = "queue-operation", operation, timestamp = Time(seconds), content, reason });
}
