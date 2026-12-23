using HAICtor.Core.Diagnostics;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers;

/// <summary>
/// Copies des fils des sessions Mistral Vibe gardées par HAICtor (éléments du fil déjà convertis), une par session
/// Vibe : une session arrêtée ou passée par Mistral s'affiche sans relancer Vibe ni lire ses fichiers.
/// </summary>
public sealed class AgentThreads(string directory)
{
    /// <summary>Fichier de la copie, null pour un identifiant qui ne peut pas servir de nom de fichier.</summary>
    public string? PathOf(string sessionId) =>
        sessionId.Length == 0 || sessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? null
            : Path.Combine(directory, sessionId + ".json");

    /// <summary>La copie existe.</summary>
    public bool Exists(string? sessionId) => sessionId is not null && PathOf(sessionId) is { } path && File.Exists(path);

    /// <summary>Éléments de la copie ; vide si elle n'existe pas ou ne se lit pas.</summary>
    public IReadOnlyList<TranscriptEntry> Read(string sessionId)
    {
        if (PathOf(sessionId) is not { } path)
            return [];
        try
        {
            return JsonFile.Load<List<TranscriptEntry>>(path, () => []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Copie du fil {sessionId} illisible", exception);
            return [];
        }
    }

    /// <summary>Remplace la copie ; un échec d'écriture est seulement journalisé.</summary>
    public void Save(string sessionId, IReadOnlyList<TranscriptEntry> entries)
    {
        if (PathOf(sessionId) is not { } path)
            return;
        try
        {
            Directory.CreateDirectory(directory);
            JsonFile.Save(path, entries);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Copie du fil {sessionId} non écrite", exception);
        }
    }
}
