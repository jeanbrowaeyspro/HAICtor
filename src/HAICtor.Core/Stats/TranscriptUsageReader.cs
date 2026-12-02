using System.Text.Json;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Stats;

/// <summary>
/// Résultat d'une lecture : réponses trouvées, position où reprendre, dernier effort et dossier de travail vus, textes
/// de la conversation (seulement si demandés).
/// </summary>
public sealed record UsageReadResult(IReadOnlyList<UsageRecord> Records, long Offset, string? Effort, string? WorkingDirectory,
    IReadOnlyList<ConversationText>? Texts = null);

/// <summary>Texte d'un message de la conversation, pour la recherche : position de sa ligne dans le fichier, heure, auteur.</summary>
public sealed record ConversationText(long Offset, DateTimeOffset At, bool FromUser, string Text);

/// <summary>
/// Lecture des réponses d'un fichier .jsonl de Claude Code à partir d'une position, jusqu'à la dernière ligne complète.
/// Une réponse s'écrit sur plusieurs lignes avec le même identifiant de message : elle n'est rendue qu'une fois, avec
/// les plus grands compteurs vus. L'effort n'est pas sur la réponse : il est pris sur la ligne api-request qui la
/// précède (params.output_config.effort), d'où l'effort passé et rendu pour enchaîner les lectures.
/// </summary>
public static class TranscriptUsageReader
{
    private static readonly byte[] AssistantMarker = "\"type\":\"assistant\""u8.ToArray();
    private static readonly byte[] RequestMarker = "\"type\":\"api-request\""u8.ToArray();
    private static readonly byte[] CwdMarker = "\"cwd\":"u8.ToArray();
    private static readonly byte[] UserMarker = "\"type\":\"user\""u8.ToArray();
    private static readonly byte[] ToolResultMarker = "\"tool_use_id\""u8.ToArray();
    private static readonly byte[] TextBlockMarker = "\"type\":\"text\""u8.ToArray();

    /// <param name="effort">Effort en cours à la position <paramref name="offset"/> (rendu par la lecture précédente).</param>
    /// <param name="fallbackSessionId">Session si les lignes n'en donnent pas (nom du fichier).</param>
    /// <param name="withTexts">Rend aussi les messages de l'utilisateur et les textes de Claude (recherche dans les sessions).</param>
    public static UsageReadResult Read(string path, long offset, string? effort, string fallbackSessionId, string? fallbackAgentId = null,
        bool withTexts = false)
    {
        byte[] bytes;
        using (var stream = SharedFile.OpenRead(path))
        {
            if (offset > stream.Length)
                offset = 0;
            bytes = SharedFile.ReadFrom(stream, offset);
        }
        var end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        var records = new Dictionary<string, UsageRecord>();
        var texts = withTexts ? new List<ConversationText>() : null;
        string? workingDirectory = null;
        var start = 0;
        while (start < end)
        {
            var newline = Array.IndexOf(bytes, (byte)'\n', start, end - start);
            var line = new ReadOnlyMemory<byte>(bytes, start, newline - start);
            var lineOffset = offset + start;
            start = newline + 1;
            var span = line.Span;
            if (texts is not null)
                AddTexts(span, lineOffset, texts);
            var isAssistant = span.IndexOf(AssistantMarker) >= 0;
            var isRequest = !isAssistant && span.IndexOf(RequestMarker) >= 0;
            if (!isAssistant && !isRequest && (workingDirectory is not null || span.IndexOf(CwdMarker) < 0))
                continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    continue;
                if (Text(root, "cwd") is { Length: > 0 } cwd)
                    workingDirectory = cwd;
                switch (Text(root, "type"))
                {
                    case "api-request":
                        effort = RequestEffort(root);
                        break;
                    case "assistant" when Response(root, effort, fallbackSessionId, fallbackAgentId) is { } record:
                        records[record.MessageId] = records.TryGetValue(record.MessageId, out var seen) ? Merge(seen, record) : record;
                        break;
                }
            }
            catch (JsonException)
            {
                FormatDrift.Shared.Report(FunctionFamily.Statistics, SessionTranscript.UnreadableLine);
            }
        }
        return new UsageReadResult([.. records.Values], offset + end, effort, workingDirectory, texts);
    }

    /// <summary>
    /// Messages de l'utilisateur et textes de Claude d'une ligne, lus comme le chat les affiche (sans réflexion, rappels
    /// du système, résultats d'outils ni lignes des sous-agents). Seules les lignes qui peuvent en contenir sont analysées.
    /// </summary>
    private static void AddTexts(ReadOnlySpan<byte> line, long offset, List<ConversationText> texts)
    {
        var isUser = line.IndexOf(UserMarker) >= 0;
        if (isUser ? line.IndexOf(ToolResultMarker) >= 0 : line.IndexOf(AssistantMarker) < 0 || line.IndexOf(TextBlockMarker) < 0)
            return;
        foreach (var entry in TranscriptEntries.Parse(System.Text.Encoding.UTF8.GetString(line), mainConversation: true))
            if (entry.Kind is TranscriptEntryKind.Prompt or TranscriptEntryKind.Text && !string.IsNullOrWhiteSpace(entry.Text))
                texts.Add(new ConversationText(offset, entry.Time, entry.Kind == TranscriptEntryKind.Prompt, entry.Text));
    }

    /// <summary>Même réponse lue deux fois : plus grands compteurs, première heure et première session gardées.</summary>
    public static UsageRecord Merge(UsageRecord first, UsageRecord second)
    {
        var a = first.Tokens;
        var b = second.Tokens;
        return first with
        {
            Effort = first.Effort ?? second.Effort,
            Tokens = new TokenCounts(Math.Max(a.Input, b.Input), Math.Max(a.CacheRead, b.CacheRead),
                Math.Max(a.CacheWrite5m, b.CacheWrite5m), Math.Max(a.CacheWrite1h, b.CacheWrite1h),
                Math.Max(a.Output, b.Output), Math.Max(a.Thinking, b.Thinking)),
            Fast = first.Fast || second.Fast,
        };
    }

    private static string? RequestEffort(JsonElement root) =>
        root.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object
        && parameters.TryGetProperty("output_config", out var output) ? Text(output, "effort") : null;

    private static UsageRecord? Response(JsonElement root, string? effort, string fallbackSessionId, string? fallbackAgentId)
    {
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
            || Text(message, "model") is not { Length: > 0 } model || model.StartsWith('<'))
            return null;
        if (Text(message, "id") is not { Length: > 0 } id || !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            FormatDrift.Shared.Report(FunctionFamily.Statistics, "réponse de .jsonl sans identifiant ou sans consommation");
            return null;
        }
        long write5m, write1h;
        if (usage.TryGetProperty("cache_creation", out var creation) && creation.ValueKind == JsonValueKind.Object)
        {
            write5m = Number(creation, "ephemeral_5m_input_tokens");
            write1h = Number(creation, "ephemeral_1h_input_tokens");
        }
        else
        {
            write5m = Number(usage, "cache_creation_input_tokens");
            write1h = 0;
        }
        var thinking = usage.TryGetProperty("output_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object
            ? Number(details, "thinking_tokens")
            : 0;
        var tokens = new TokenCounts(Number(usage, "input_tokens"), Number(usage, "cache_read_input_tokens"),
            write5m, write1h, Number(usage, "output_tokens"), thinking);
        return new UsageRecord(id, Text(root, "sessionId") ?? fallbackSessionId, Text(root, "agentId") ?? fallbackAgentId,
            Timestamp(root), model, effort, tokens, Text(usage, "speed") == "fast");
    }
}
