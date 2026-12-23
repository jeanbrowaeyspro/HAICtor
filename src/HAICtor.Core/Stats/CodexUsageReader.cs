using System.Text;
using System.Text.Json;
using HAICtor.Core.Storage;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Stats;

/// <summary>Journal d'un fil de Codex : ses réponses, son dossier de travail, et le fil parent si c'est un sous-agent.</summary>
public sealed record CodexThreadUsage(string ThreadId, string? ParentThreadId, string? AgentType, string? WorkingDirectory,
    IReadOnlyList<UsageRecord> Records)
{
    public bool IsSubagent => ParentThreadId is { Length: > 0 };
}

/// <summary>
/// Lecture des journaux de Codex (&lt;CODEX_HOME&gt;\sessions\AAAA\MM\JJ\rollout-*.jsonl, puis archived_sessions). Le fichier
/// est relu en entier à chaque changement : les identifiants des réponses sont stables, la base ne les compte qu'une fois.
/// </summary>
public static class CodexUsageReader
{
    private static string Home() => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    public static IReadOnlyList<string> SessionsDirectories() =>
        [Path.Combine(Home(), "sessions"), Path.Combine(Home(), "archived_sessions")];

    /// <summary>Noms des fils donnés par Codex (session_index.jsonl), le dernier l'emporte.</summary>
    public static IReadOnlyDictionary<string, string> Titles()
    {
        var titles = new Dictionary<string, string>();
        var path = Path.Combine(Home(), "session_index.jsonl");
        if (!File.Exists(path))
            return titles;
        foreach (var line in Lines(path))
            using (var document = Parse(line))
                if (document is not null && Text(document.RootElement, "id") is { Length: > 0 } id
                    && Text(document.RootElement, "thread_name") is { Length: > 0 } name)
                    titles[id] = name;
        return titles;
    }

    /// <summary>Journal d'un fil ; null sans en-tête de session.</summary>
    public static CodexThreadUsage? Read(string path)
    {
        string? thread = null, parent = null, agentType = null, directory = null, model = null, effort = null;
        var records = new List<UsageRecord>();
        long total = 0;
        foreach (var line in Lines(path))
        {
            // Seules ces lignes servent : les autres (messages, outils) ne sont pas analysées.
            if (!line.Contains("\"session_meta\"", StringComparison.Ordinal) && !line.Contains("\"turn_context\"", StringComparison.Ordinal)
                && !line.Contains("\"token_count\"", StringComparison.Ordinal))
                continue;
            using var document = Parse(line);
            if (document is null || !document.RootElement.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
                continue;
            var type = Text(document.RootElement, "type");
            if (type == "session_meta" && thread is null)
            {
                thread = Text(payload, "id");
                directory = Text(payload, "cwd");
                parent = Text(payload, "parent_thread_id");
                agentType = Text(payload, "thread_source");
            }
            else if (type == "turn_context")
            {
                model = Text(payload, "model") ?? model;
                effort = Text(payload, "effort");
            }
            else if (type == "event_msg" && thread is not null && Text(payload, "type") == "token_count"
                && Object(payload, "info") is { } info && Object(info, "total_token_usage") is { } cumulated
                && Object(info, "last_token_usage") is { } last)
            {
                // Le même relevé est répété quand seules les limites changent : cumul inchangé, rien de consommé.
                var now = Number(cumulated, "total_tokens");
                if (now == total || !DateTimeOffset.TryParse(Text(document.RootElement, "timestamp"), out var at))
                    continue;
                total = now;
                // Codex compte le cache dans l'entrée, la base le compte à part.
                var read = Number(last, "cached_input_tokens");
                var written = Number(last, "cache_write_input_tokens");
                var tokens = new TokenCounts(Math.Max(0, Number(last, "input_tokens") - read - written), read, written, 0,
                    Number(last, "output_tokens"), Number(last, "reasoning_output_tokens"));
                var sub = parent is { Length: > 0 };
                records.Add(new UsageRecord($"codex:{thread}:{at.ToUnixTimeMilliseconds()}", sub ? parent! : thread,
                    sub ? thread : null, at, model ?? "codex", effort, tokens, false));
            }
        }
        return thread is null ? null : new CodexThreadUsage(thread, parent, agentType, directory, records);
    }

    private static JsonElement? Object(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    /// <summary>Ligne en cours d'écriture : ignorée, relue quand le fichier aura grandi.</summary>
    private static JsonDocument? Parse(string line)
    {
        try
        {
            return JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Lines(string path)
    {
        using var stream = SharedFile.OpenRead(path);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            yield return line;
    }
}
