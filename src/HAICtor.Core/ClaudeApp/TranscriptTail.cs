using System.Text;
using System.Text.RegularExpressions;
using HAICtor.Core.Storage;

namespace HAICtor.Core.ClaudeApp;

/// <summary>Ce que l'application Claude reprend de la fin du fichier .jsonl d'une session.</summary>
/// <param name="Model">Dernier modèle écrit (claude-...), null s'il n'y en a pas.</param>
/// <param name="BridgeSessionId">
/// Dernière session Remote Control ouverte par Claude Code, sous le nom que lui donne l'application (session_...),
/// null s'il n'y en a pas. Claude Code l'écrit dans ses lignes "bridge-session" sous la forme cse_..., avec le même
/// suffixe, et la vide ("") quand il la ferme.
/// </param>
internal sealed partial record TranscriptTail(string? Model, string? BridgeSessionId)
{
    private const int SearchLength = 256 * 1024;
    private const string BridgePrefix = "session_";

    private static readonly TranscriptTail Empty = new(null, null);

    public static TranscriptTail Read(string transcript)
    {
        try
        {
            using var stream = SharedFile.OpenRead(transcript);
            var text = Encoding.UTF8.GetString(SharedFile.ReadFrom(stream, Math.Max(0, stream.Length - SearchLength)));
            return new(Last(ModelField(), text), Last(BridgeField(), text) is { } bridge ? BridgePrefix + bridge : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    private static string? Last(Regex field, string text) =>
        field.Matches(text) is { Count: > 0 } matches ? matches[^1].Groups[1].Value : null;

    [GeneratedRegex("\"model\":\"(claude-[^\"]+)\"")]
    private static partial Regex ModelField();

    [GeneratedRegex("\"bridgeSessionId\":\"cse_([A-Za-z0-9]+)\"")]
    private static partial Regex BridgeField();
}
