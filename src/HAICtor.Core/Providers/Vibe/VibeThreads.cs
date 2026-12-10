using HAICtor.Core.Diagnostics;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Providers.Vibe;

/// <summary>
/// Copies des fils des sessions Mistral Vibe gardées par HAICtor (éléments du fil déjà convertis), une par session
/// Vibe : une session arrêtée ou passée par Mistral s'affiche sans relancer Vibe ni lire ses fichiers.
/// </summary>
public sealed class VibeThreads(string directory)
{
    /// <summary>Fichier de la copie, null pour un identifiant qui ne peut pas servir de nom de fichier.</summary>
    public string? PathOf(string vibeSessionId) =>
        vibeSessionId.Length == 0 || vibeSessionId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? null
            : Path.Combine(directory, vibeSessionId + ".json");

    /// <summary>La copie existe.</summary>
    public bool Exists(string? vibeSessionId) => vibeSessionId is not null && PathOf(vibeSessionId) is { } path && File.Exists(path);

    /// <summary>Éléments de la copie ; vide si elle n'existe pas ou ne se lit pas.</summary>
    public IReadOnlyList<TranscriptEntry> Read(string vibeSessionId)
    {
        if (PathOf(vibeSessionId) is not { } path)
            return [];
        try
        {
            return JsonFile.Load<List<TranscriptEntry>>(path, () => []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Copie du fil Mistral {vibeSessionId} illisible", exception);
            return [];
        }
    }

    /// <summary>Remplace la copie ; un échec d'écriture est seulement journalisé.</summary>
    public void Save(string vibeSessionId, IReadOnlyList<TranscriptEntry> entries)
    {
        if (PathOf(vibeSessionId) is not { } path)
            return;
        try
        {
            Directory.CreateDirectory(directory);
            JsonFile.Save(path, entries);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Copie du fil Mistral {vibeSessionId} non écrite", exception);
        }
    }
}
