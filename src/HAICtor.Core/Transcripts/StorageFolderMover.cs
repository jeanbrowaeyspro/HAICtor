namespace HAICtor.Core.Transcripts;

/// <summary>
/// Déplace tout le dossier de stockage de Claude Code d'un dossier de travail (historiques, mémoire automatique) vers
/// celui d'un autre dossier, quand un projet change de dossier. Les dossiers de même nom sont réunis. Rien n'est
/// jamais écrasé : un fichier déjà présent à l'arrivée, ou verrouillé, reste dans l'ancien dossier.
/// </summary>
public static class StorageFolderMover
{
    /// <summary>
    /// Déplace le contenu, sauf l'historique (fichier .jsonl et dossier &lt;identifiant&gt;) des sessions gardées :
    /// sessions en cours dont le déplacement attend la pause de Claude, ou ouvertes hors de HAICtor.
    /// </summary>
    /// <returns>Chemins laissés dans l'ancien dossier faute de pouvoir les déplacer.</returns>
    public static IReadOnlyList<string> Move(string sourceRoot, string sourceFolder, string targetRoot, string targetFolder,
        IEnumerable<Guid> keptSessions)
    {
        var source = TranscriptLocator.StorageFolder(sourceRoot, sourceFolder);
        var target = TranscriptLocator.StorageFolder(targetRoot, targetFolder);
        if (!Directory.Exists(source)
            || string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            return [];
        var kept = keptSessions.SelectMany(id => new[] { TranscriptLocator.FileName(id), id.ToString("D") })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = new List<string>();
        MoveContents(source, target, kept, left);
        DeleteIfEmpty(source);
        return left;
    }

    private static void MoveContents(string source, string target, IReadOnlySet<string> kept, List<string> left)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source).ToList())
        {
            var name = Path.GetFileName(file);
            if (kept.Contains(name))
                continue;
            var destination = Path.Combine(target, name);
            if (File.Exists(destination) || Directory.Exists(destination) || !TryRun(() => File.Move(file, destination)))
                left.Add(file);
        }
        foreach (var directory in Directory.EnumerateDirectories(source).ToList())
        {
            var name = Path.GetFileName(directory);
            if (kept.Contains(name))
                continue;
            var destination = Path.Combine(target, name);
            if (File.Exists(destination))
            {
                left.Add(directory);
                continue;
            }
            // Dossier absent à l'arrivée : déplacé d'un bloc (même disque), sinon réuni fichier par fichier.
            if (!Directory.Exists(destination) && TryRun(() => Directory.Move(directory, destination)))
                continue;
            MoveContents(directory, destination, new HashSet<string>(), left);
            DeleteIfEmpty(directory);
        }
    }

    private static bool TryRun(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void DeleteIfEmpty(string directory)
    {
        if (!Directory.EnumerateFileSystemEntries(directory).Any())
            TryRun(() => Directory.Delete(directory));
    }
}
