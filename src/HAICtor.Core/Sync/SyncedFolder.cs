namespace HAICtor.Core.Sync;

/// <summary>
/// Dossier du poste rangé dans le dépôt sous <paramref name="Prefix"/> : fichiers de sa racine et dossiers (avec leur
/// contenu) d'une liste blanche. Rien d'autre n'est jamais lu.
/// </summary>
internal sealed record SyncedFolder(string Prefix, IReadOnlyList<string> Files, IReadOnlyList<string> Directories)
{
    /// <summary>Clé du dépôt d'un fichier du dossier, null s'il n'est pas synchronisé.</summary>
    public string? KeyOf(string directory, string fullPath)
    {
        var relative = Path.GetRelativePath(directory, fullPath).Replace('\\', '/');
        return IsRelativePath(relative) ? Prefix + relative : null;
    }

    public bool Contains(string key) =>
        key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && IsRelativePath(key[Prefix.Length..]);

    /// <summary>Chemin dans <paramref name="directory"/> d'une clé de ce dossier, null pour une autre clé.</summary>
    public string? LocalPath(string directory, string key) =>
        Contains(key) ? Path.Combine(directory, key[Prefix.Length..].Replace('/', Path.DirectorySeparatorChar)) : null;

    private bool IsRelativePath(string relative)
    {
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return false;
        var parts = relative.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".."))
            return false;
        if (parts.Length == 1)
            return Files.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
        return Directories.Contains(parts[0], StringComparer.OrdinalIgnoreCase)
            && !parts[1..^1].Any(ConfigSelection.IsSkippedDirectory);
    }

    /// <summary>Fichiers candidats (clé, chemin complet), sans les liens symboliques ni les fichiers trop gros.</summary>
    public IEnumerable<(string Key, string FullPath)> Enumerate(string directory)
    {
        if (!Directory.Exists(directory))
            yield break;
        foreach (var name in Files)
        {
            var file = new FileInfo(Path.Combine(directory, name));
            if (ConfigSelection.IsCandidate(file))
                yield return (Prefix + name, file.FullName);
        }
        foreach (var name in Directories)
        {
            var folder = new DirectoryInfo(Path.Combine(directory, name));
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            foreach (var file in ConfigSelection.EnumerateTree(folder))
                yield return (Prefix + Path.GetRelativePath(directory, file.FullName).Replace('\\', '/'), file.FullName);
        }
    }
}
