using System.Text.Json;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Usage;

/// <summary>Jeton de connexion de Claude Code à son compte et son heure d'expiration, si elle est connue.</summary>
public sealed record OAuthToken(string AccessToken, DateTimeOffset? ExpiresAt)
{
    /// <summary>Jeton expiré à l'heure <paramref name="now"/>.</summary>
    public bool IsExpired(DateTimeOffset now) => ExpiresAt <= now;

    /// <summary>Jamais le jeton lui-même dans un texte (journal, débogage).</summary>
    public override string ToString() => $"OAuthToken(expires {ExpiresAt:O})";
}

/// <summary>
/// Jeton de connexion de Claude Code, lu dans le fichier .credentials.json de son dossier de config
/// (claudeAiOauth.accessToken, claudeAiOauth.expiresAt en millisecondes). HAICtor ne fait que le lire, à chaque
/// interrogation du service d'utilisation : Claude Code le renouvelle lui-même.
/// </summary>
public static class ClaudeCredentials
{
    public const string FileName = ".credentials.json";

    /// <summary>Fichier du dossier de config de Claude Code (CLAUDE_CONFIG_DIR, sinon %USERPROFILE%\.claude).</summary>
    public static string DefaultPath() => Path.Combine(TranscriptLocator.ConfigDirectory(), FileName);

    /// <summary>Jeton du fichier, null si le fichier manque, est illisible ou n'a pas de jeton.</summary>
    public static OAuthToken? Read(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Jeton du contenu du fichier, null s'il n'y est pas.</summary>
    public static OAuthToken? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("claudeAiOauth", out var oauth)
                || oauth.ValueKind != JsonValueKind.Object
                || !oauth.TryGetProperty("accessToken", out var token)
                || token.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(token.GetString()))
                return null;
            DateTimeOffset? expiresAt = oauth.TryGetProperty("expiresAt", out var expires)
                                        && expires.ValueKind == JsonValueKind.Number
                                        && expires.TryGetInt64(out var milliseconds)
                ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
                : null;
            return new OAuthToken(token.GetString()!, expiresAt);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
