using System.Text;
using HAICtor.Core.Json;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Copie du fichier .jsonl d'une session sous un autre identifiant, rangée à côté de lui : Claude Code la reprend
/// (--resume) comme une session à part. Sert au compactage en arrière-plan et à la duplication d'une session.
/// </summary>
public static class TranscriptCopy
{
    /// <summary>
    /// Lignes terminées par un saut de ligne à partir de l'octet <paramref name="offset"/>, et nombre d'octets qu'elles
    /// occupent, lecture partagée avec Claude Code (la dernière ligne, en cours d'écriture, est laissée).
    /// </summary>
    public static (List<string> Lines, long Bytes) ReadCompleteLines(string path, long offset)
    {
        using var stream = SharedFile.OpenRead(path);
        if (offset > stream.Length)
            return ([], 0);
        var bytes = SharedFile.ReadFrom(stream, offset);
        var end = Array.LastIndexOf(bytes, (byte)'\n');
        if (end < 0)
            return ([], 0);
        return ([.. Encoding.UTF8.GetString(bytes, 0, end).Split('\n').Select(line => line.TrimEnd('\r'))], end + 1);
    }

    /// <summary>Écrit les lignes à côté du fichier source, l'identifiant de la session remplacé par celui de la copie ; rend le chemin de la copie.</summary>
    public static string Write(string sourcePath, Guid sourceId, Guid copyId, IEnumerable<string> lines)
    {
        var copyPath = Path.Combine(Path.GetDirectoryName(sourcePath)!, TranscriptLocator.FileName(copyId));
        var source = sourceId.ToString("D");
        var copy = copyId.ToString("D");
        var text = new StringBuilder();
        foreach (var line in lines)
            text.Append(line.Replace(source, copy, StringComparison.OrdinalIgnoreCase)).Append('\n');
        File.WriteAllText(copyPath, text.ToString(), new UTF8Encoding(false));
        return copyPath;
    }

    /// <summary>
    /// Copie de la conversation jusqu'avant la ligne <paramref name="untilUuid"/> (le message suivant celui où l'on
    /// duplique), ou entière sans elle ; rend le chemin de la copie.
    /// </summary>
    public static string Duplicate(string sourcePath, Guid sourceId, Guid copyId, string? untilUuid) =>
        Write(sourcePath, sourceId, copyId, ReadCompleteLines(sourcePath, 0).Lines.TakeWhile(line => untilUuid is null || Uuid(line) != untilUuid));

    private static string? Uuid(string line)
    {
        using var document = JsonText.TryParse(line);
        return document?.RootElement is { ValueKind: System.Text.Json.JsonValueKind.Object } root ? JsonText.Text(root, "uuid") : null;
    }
}
