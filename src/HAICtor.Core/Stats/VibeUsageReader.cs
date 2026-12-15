using System.Text.Json;
using HAICtor.Core.Storage;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Stats;

/// <summary>
/// Session Mistral Vibe lue dans son résumé (&lt;VIBE_HOME&gt;\logs\session\unified\&lt;id&gt;\listing-summary.json) :
/// cumul des jetons depuis sa création, modèle et effort en cours, dossier de travail, titre, session racine si c'est un
/// sous-agent.
/// </summary>
public sealed record VibeSessionUsage(string SessionId, string? RootSessionId, DateTimeOffset UpdatedAt, string Model, string? Effort,
    string? WorkingDirectory, string? Title, TokenCounts Total)
{
    /// <summary>Préfixe des identifiants des relevés de cette session dans la base.</summary>
    public string RecordPrefix => VibeUsageReader.RecordPrefix(SessionId);

    /// <summary>Sous-agent : session racine différente de la session elle-même.</summary>
    public bool IsSubagent => RootSessionId is { Length: > 0 } root && root != SessionId;

    /// <summary>
    /// Jetons consommés depuis le cumul <paramref name="known"/> déjà enregistré, en un relevé daté de la dernière mise
    /// à jour de la session ; null si rien n'a été consommé depuis.
    /// </summary>
    public UsageRecord? Since(TokenCounts known)
    {
        var added = new TokenCounts(Math.Max(0, Total.Input - known.Input), Math.Max(0, Total.CacheRead - known.CacheRead), 0, 0,
            Math.Max(0, Total.Output - known.Output), 0);
        return added.Total == 0
            ? null
            : new UsageRecord(RecordPrefix + UpdatedAt.ToUnixTimeMilliseconds(), IsSubagent ? RootSessionId! : SessionId,
                IsSubagent ? SessionId : null, UpdatedAt, Model, Effort, added, false);
    }
}

/// <summary>
/// Lecture des résumés des sessions Mistral Vibe. Vibe ne note que le cumul de chaque session : chaque lecture qui le
/// trouve augmenté enregistre la différence comme un relevé, daté de la dernière mise à jour de la session.
/// </summary>
public static class VibeUsageReader
{
    public const string SummaryFile = "listing-summary.json";

    /// <summary>Dossier des sessions de Vibe (VIBE_HOME, sinon .vibe dans le profil de l'utilisateur).</summary>
    public static string SessionsDirectory() =>
        Path.Combine(Environment.GetEnvironmentVariable("VIBE_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vibe"), "logs", "session", "unified");

    public static string RecordPrefix(string sessionId) => $"vibe:{sessionId}:";

    /// <summary>Résumé d'une session ; null s'il ne se lit pas ou n'a pas de compteur.</summary>
    public static VibeSessionUsage? Read(string path)
    {
        using var stream = SharedFile.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("entry", out var entry) || entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("session", out var session) || session.ValueKind != JsonValueKind.Object
            || Text(session, "id") is not { Length: > 0 } id
            || !session.TryGetProperty("tokenUsage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return null;
        var metadata = entry.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object ? meta : default;
        string? Meta(string name) => metadata.ValueKind == JsonValueKind.Object ? Text(metadata, name) : null;
        // Vibe compte le cache lu dans l'entrée, la base le compte à part (comme Claude).
        var cached = Number(usage, "cachedInputTokens");
        var total = new TokenCounts(Math.Max(0, Number(usage, "inputTokens") - cached), cached, 0, 0, Number(usage, "outputTokens"), 0);
        var updated = Number(session, "updatedAt");
        return new VibeSessionUsage(id, Text(session, "rootSessionId"),
            updated > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(updated) : File.GetLastWriteTimeUtc(path),
            Meta("active_model") is { Length: > 0 } model ? model : "mistral", Meta("reasoning_effort") is { Length: > 0 } effort ? effort : null,
            Meta("cwd"), Text(session, "title"), total);
    }
}
