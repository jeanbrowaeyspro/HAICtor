namespace HAICtor.Core.Relay;

/// <summary>Bilan d'un nettoyage du relais : dossiers supprimés, fichiers events.jsonl raccourcis.</summary>
public sealed record RelayCleanup(int DeletedFolders, int TrimmedFiles);

/// <summary>
/// Nettoyage des dossiers du relais (<see cref="RelayFiles"/>) : dossier d'une session supprimée, dossiers orphelins,
/// events.jsonl trop gros des sessions arrêtées. Ne touche jamais le dossier d'une session en cours ni un dossier
/// écrit récemment (session lancée par une autre instance de HAICtor). Aucune exception remontée : un fichier verrouillé
/// est laissé tel quel, il sera repris au prochain démarrage.
/// </summary>
public static class RelayCleaner
{
    /// <summary>Taille au-delà de laquelle events.jsonl est raccourci.</summary>
    public const long MaxEventsBytes = 1024 * 1024;

    /// <summary>Taille gardée à la fin d'un events.jsonl raccourci (lignes entières).</summary>
    public const long KeptEventsBytes = 256 * 1024;

    /// <summary>Un dossier écrit depuis moins longtemps est considéré comme celui d'une session en cours.</summary>
    public static readonly TimeSpan RecentActivity = TimeSpan.FromMinutes(10);

    /// <summary>Supprime le dossier de la session ; faux s'il n'a pas pu l'être (fichier verrouillé).</summary>
    public static bool DeleteSessionFolder(string root, Guid sessionId) =>
        TryDelete(Path.Combine(root, RelayFiles.Key(sessionId)));

    /// <summary>
    /// Nettoyage du démarrage : supprime les dossiers des sessions inconnues, raccourcit l'events.jsonl trop gros
    /// des autres en gardant sa fin. Les dossiers dont le nom n'est pas un identifiant de session sont ignorés.
    /// </summary>
    /// <param name="knownSessions">Sessions du catalogue (sessions.json).</param>
    /// <param name="isRunning">Vrai pour une session en cours : son dossier n'est pas touché.</param>
    /// <param name="now">Heure de référence pour <see cref="RecentActivity"/> ; par défaut l'heure actuelle.</param>
    public static RelayCleanup CleanUp(string root, IEnumerable<Guid> knownSessions, Func<Guid, bool> isRunning,
        DateTime? now = null, long maxEventsBytes = MaxEventsBytes, long keptEventsBytes = KeptEventsBytes)
    {
        var known = knownSessions.ToHashSet();
        var recentLimit = (now ?? DateTime.UtcNow) - RecentActivity;
        int deleted = 0, trimmed = 0;
        foreach (var folder in SessionFolders(root))
        {
            var id = Guid.ParseExact(Path.GetFileName(folder), "N");
            if (isRunning(id) || WrittenSince(folder, recentLimit))
                continue;
            if (!known.Contains(id))
            {
                if (TryDelete(folder))
                    deleted++;
            }
            else if (TryTrim(Path.Combine(folder, RelayFiles.EventsFileName), maxEventsBytes, keptEventsBytes))
            {
                trimmed++;
            }
        }
        return new RelayCleanup(deleted, trimmed);
    }

    /// <summary>Sous-dossiers dont le nom est un identifiant de session ; aucun si la racine est absente ou illisible.</summary>
    private static List<string> SessionFolders(string root)
    {
        try
        {
            return Directory.Exists(root)
                ? Directory.EnumerateDirectories(root).Where(f => RelayFiles.SessionFolder(root, Path.GetFileName(f)) is not null).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool WrittenSince(string folder, DateTime limitUtc)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Any(f => File.GetLastWriteTimeUtc(f) >= limitUtc);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool TryDelete(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return false;
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Garde les dernières lignes entières (au plus <paramref name="keptBytes"/>) d'un fichier plus gros que
    /// <paramref name="maxBytes"/> : copie dans un fichier temporaire puis remplacement. Faux si rien n'a changé.
    /// </summary>
    private static bool TryTrim(string path, long maxBytes, long keptBytes)
    {
        var temporary = SafeFile.TemporaryPath(path);
        try
        {
            // Partage en lecture seule : un relais qui écrirait encore rend l'ouverture impossible.
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (source.Length <= maxBytes)
                    return false;
                source.Position = source.Length - Math.Min(keptBytes, source.Length);
                SkipPartialLine(source);
                using var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
                source.CopyTo(target);
            }
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            SafeFile.TryDelete(temporary);
        }
    }

    /// <summary>Avance après la prochaine fin de ligne, sauf en début de fichier ou juste après une fin de ligne.</summary>
    private static void SkipPartialLine(FileStream stream)
    {
        if (stream.Position == 0)
            return;
        stream.Position--;
        int value;
        while ((value = stream.ReadByte()) >= 0 && value != '\n')
        {
        }
    }
}
