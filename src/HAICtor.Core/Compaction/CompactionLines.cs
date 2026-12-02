using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Json;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Compaction;

/// <summary>
/// Compactage écrit par HAICtor dans le fichier .jsonl de la session, Claude Code arrêté : une ligne de coupure
/// (compact_boundary) puis une ligne de résumé (isCompactSummary), comme /compact les écrit. Repris ensuite par
/// --resume sous le même identifiant, Claude Code ne relit que le résumé et la suite, et la session garde ce qui
/// est lié à son identifiant (groupe d'onglets Claude in Chrome). Format validé avec Claude Code 2.1.334.
/// </summary>
public static class CompactionLines
{
    /// <summary>Champs repris de la dernière ligne de la conversation sur les deux lignes ajoutées.</summary>
    private static readonly string[] Inherited = ["cwd", "sessionId", "version", "gitBranch", "userType", "entrypoint"];

    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Essais d'écriture tant que le fichier reste ouvert par le Claude Code qui vient d'être arrêté.</summary>
    private const int Attempts = 10;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Ajoute la coupure et le résumé à la fin du fichier. Une dernière ligne incomplète (Claude Code arrêté en
    /// pleine écriture) est retirée : illisible, elle collerait à la coupure.
    /// </summary>
    public static void Append(string path, string summary)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                AppendOnce(path, summary);
                return;
            }
            catch (IOException) when (attempt < Attempts)
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }

    private static void AppendOnce(string path, string summary)
    {
        var (lines, bytes) = TranscriptCopy.ReadCompleteLines(path, 0);
        var last = LastConversationLine(lines);
        var now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        var boundaryUuid = Guid.NewGuid().ToString("D");

        var boundary = Base(last);
        boundary["parentUuid"] = null;
        boundary["logicalParentUuid"] = last is { } parent ? JsonText.Text(parent, "uuid") : null;
        boundary["isSidechain"] = false;
        boundary["type"] = "system";
        boundary["subtype"] = "compact_boundary";
        boundary["content"] = "Conversation compacted";
        boundary["level"] = "info";
        boundary["timestamp"] = now;
        boundary["uuid"] = boundaryUuid;
        boundary["compactMetadata"] = new JsonObject { ["trigger"] = "manual", ["preTokens"] = ContextTokens(lines) };

        var summaryLine = Base(last);
        summaryLine["parentUuid"] = boundaryUuid;
        summaryLine["isSidechain"] = false;
        summaryLine["type"] = "user";
        summaryLine["isCompactSummary"] = true;
        summaryLine["isVisibleInTranscriptOnly"] = true;
        summaryLine["timestamp"] = now;
        summaryLine["uuid"] = Guid.NewGuid().ToString("D");
        summaryLine["message"] = new JsonObject { ["role"] = "user", ["content"] = summary };

        var text = boundary.ToJsonString(Options) + "\n" + summaryLine.ToJsonString(Options) + "\n";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        stream.SetLength(bytes);
        stream.Seek(bytes, SeekOrigin.Begin);
        var encoded = new UTF8Encoding(false).GetBytes(text);
        stream.Write(encoded);
    }

    /// <summary>Dernière ligne de la conversation principale qui a un uuid (sous-agents exclus) ; null s'il n'y en a pas.</summary>
    private static JsonElement? LastConversationLine(List<string> lines)
    {
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            using var document = JsonText.TryParse(lines[index]);
            if (document?.RootElement is { ValueKind: JsonValueKind.Object } root && JsonText.Text(root, "uuid") is not null
                && !TranscriptJson.Bool(root, "isSidechain"))
                return root.Clone();
        }
        return null;
    }

    private static JsonObject Base(JsonElement? last)
    {
        var line = new JsonObject();
        if (last is not { } root)
            return line;
        foreach (var name in Inherited)
            if (root.TryGetProperty(name, out var value))
                line[name] = JsonNode.Parse(value.GetRawText());
        return line;
    }

    /// <summary>Contexte du dernier appel au modèle (jetons d'entrée, cache compris) ; 0 s'il est inconnu.</summary>
    private static long ContextTokens(List<string> lines)
    {
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            using var document = JsonText.TryParse(lines[index]);
            if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root || JsonText.Text(root, "type") != "assistant"
                || TranscriptJson.Bool(root, "isSidechain")
                || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                continue;
            return Tokens(usage, "input_tokens") + Tokens(usage, "cache_read_input_tokens") + Tokens(usage, "cache_creation_input_tokens");
        }
        return 0;
    }

    private static long Tokens(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out var value) && value.TryGetInt64(out var tokens) ? tokens : 0;
}
