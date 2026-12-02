using System.Text.Json;
using HAICtor.Core.Json;
using HAICtor.Core.Transcripts;
using static HAICtor.Core.Transcripts.TranscriptCopy;

namespace HAICtor.Core.Compaction;

/// <summary>Échange visible de la conversation : demande de l'utilisateur ou réponse de Claude.</summary>
public sealed record ConversationExchange(bool FromUser, string Text);

/// <summary>
/// Résumé d'une session et derniers échanges d'avant le résumé que /compact garde tels quels au lieu de les résumer
/// (aucun pour un résumé demandé explicitement).
/// </summary>
public sealed record CompactSummary(string Text, IReadOnlyList<ConversationExchange> Kept);

/// <summary>
/// Copie jetable du fichier .jsonl d'une session, rangée à côté de lui sous un autre identifiant (que Claude Code
/// reprend avec --resume), et lectures faites pour le compactage : résumé écrit dans la copie, échanges ajoutés à
/// l'original depuis la copie.
/// </summary>
public sealed class CompactionTranscript
{
    private CompactionTranscript(string sourcePath, Guid sourceId, string copyPath, Guid copyId, int lineCount, long sourceBytes)
    {
        SourcePath = sourcePath;
        SourceId = sourceId;
        CopyPath = copyPath;
        CopyId = copyId;
        LineCount = lineCount;
        SourceBytes = sourceBytes;
    }

    /// <summary>Fichier de la session, qui continue de s'allonger pendant le compactage.</summary>
    public string SourcePath { get; }

    public Guid SourceId { get; }

    public string CopyPath { get; }

    public Guid CopyId { get; }

    /// <summary>Lignes complètes copiées : les suivantes de l'original sont les échanges faits entre-temps.</summary>
    public int LineCount { get; }

    /// <summary>Octets de l'original copiés (lignes complètes) : les échanges faits entre-temps se lisent à partir de là.</summary>
    public long SourceBytes { get; }

    /// <summary>
    /// Copie les lignes complètes du fichier (pas la dernière si Claude Code est en train de l'écrire), l'identifiant
    /// de la session remplacé par celui de la copie.
    /// </summary>
    public static CompactionTranscript Create(string sourcePath, Guid sourceId, Guid copyId)
    {
        var (lines, bytes) = ReadCompleteLines(sourcePath, 0);
        var copyPath = TranscriptCopy.Write(sourcePath, sourceId, copyId, lines);
        return new CompactionTranscript(sourcePath, sourceId, copyPath, copyId, lines.Count, bytes);
    }

    /// <summary>
    /// Résumé écrit par /compact dans la copie (dernière ligne isCompactSummary après la coupure), sinon null. Le
    /// chemin de l'historique complet qu'il cite est celui de la session, pas celui de la copie qui sera supprimée.
    /// Les échanges gardés tels quels sont ceux que la ligne de coupure (compact_boundary) désigne par leur uuid.
    /// </summary>
    public CompactSummary? ReadCompactSummary()
    {
        var lines = ReadCompleteLines(CopyPath, 0).Lines;
        string? summary = null;
        HashSet<string> kept = [];
        foreach (var line in lines.Skip(LineCount))
        {
            using var document = JsonText.TryParse(line);
            if (document?.RootElement is not { } root)
                continue;
            if (JsonText.Text(root, "subtype") == "compact_boundary")
                kept = PreservedUuids(root);
            else if (TranscriptJson.Bool(root, "isCompactSummary") && root.TryGetProperty("message", out var message)
                && MessageText(message) is { Length: > 0 } text)
                summary = text.Replace(CopyId.ToString("D"), SourceId.ToString("D"), StringComparison.OrdinalIgnoreCase);
        }
        return summary is null
            ? null
            : new CompactSummary(summary, Exchanges(lines.Take(LineCount), root => kept.Contains(JsonText.Text(root, "uuid") ?? "")));
    }

    /// <summary>Demandes de l'utilisateur et réponses de Claude ajoutées à l'original depuis la copie, dans l'ordre.</summary>
    public IReadOnlyList<ConversationExchange> ReadLaterExchanges() => Exchanges(ReadCompleteLines(SourcePath, SourceBytes).Lines, _ => true);

    /// <summary>Claude Code a compacté la session (ligne compact_boundary) depuis la copie.</summary>
    public bool CompactedSince() => ReadCompleteLines(SourcePath, SourceBytes).Lines.Any(line =>
    {
        using var document = JsonText.TryParse(line);
        return document?.RootElement is { ValueKind: JsonValueKind.Object } root && JsonText.Text(root, "subtype") == "compact_boundary";
    });

    /// <summary>Demandes et réponses visibles des lignes retenues par <paramref name="include"/>, dans l'ordre.</summary>
    private static List<ConversationExchange> Exchanges(IEnumerable<string> lines, Func<JsonElement, bool> include)
    {
        var exchanges = new List<ConversationExchange>();
        foreach (var line in lines)
        {
            using var document = JsonText.TryParse(line);
            if (document?.RootElement is not { } root || TranscriptJson.Bool(root, "isSidechain") || TranscriptJson.Bool(root, "isMeta")
                || TranscriptJson.Bool(root, "isCompactSummary") || !include(root) || !root.TryGetProperty("message", out var message))
                continue;
            var type = JsonText.Text(root, "type");
            if (type is not ("user" or "assistant") || MessageText(message) is not { Length: > 0 } text
                || type == "user" && IsCommandEcho(text))
                continue;
            exchanges.Add(new ConversationExchange(type == "user", text));
        }
        return exchanges;
    }

    /// <summary>Supprime la copie et le dossier que Claude Code a pu ranger à côté d'elle.</summary>
    public void Delete()
    {
        try
        {
            File.Delete(CopyPath);
            var folder = TranscriptLocator.SessionFolder(CopyPath, CopyId);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Fichier encore ouvert : la copie reste, sans gêner la session.
        }
    }

    /// <summary>Texte d'un message : chaîne, ou blocs de texte (résultats d'outils, réflexion et appels exclus).</summary>
    private static string? MessageText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
            return null;
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString()?.Trim();
        var texts = TranscriptJson.Blocks(message)
            .Where(block => JsonText.Text(block, "type") == "text")
            .Select(block => JsonText.Text(block, "text"))
            .Where(text => !string.IsNullOrWhiteSpace(text));
        return string.Join("\n\n", texts).Trim();
    }

    /// <summary>Commande "/" tapée dans le terminal et sa sortie, rangées par Claude Code comme des messages de l'utilisateur.</summary>
    private static bool IsCommandEcho(string text) =>
        text.StartsWith("<command-", StringComparison.Ordinal) || text.StartsWith("<local-command-", StringComparison.Ordinal);

    /// <summary>uuid des messages gardés tels quels : compactMetadata.preservedMessages.uuids de la ligne de coupure.</summary>
    private static HashSet<string> PreservedUuids(JsonElement boundary) =>
        boundary.TryGetProperty("compactMetadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
        && metadata.TryGetProperty("preservedMessages", out var preserved) && preserved.ValueKind == JsonValueKind.Object
        && preserved.TryGetProperty("uuids", out var uuids) && uuids.ValueKind == JsonValueKind.Array
            ? uuids.EnumerateArray().Where(uuid => uuid.ValueKind == JsonValueKind.String).Select(uuid => uuid.GetString()!).ToHashSet()
            : [];
}
