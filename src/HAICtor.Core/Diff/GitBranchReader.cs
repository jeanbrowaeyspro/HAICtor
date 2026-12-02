namespace HAICtor.Core.Diff;

/// <summary>
/// Branche Git d'un dossier, lue directement dans le fichier HEAD du dépôt (sans lancer git) : assez rapide pour être
/// lue à chaque affichage de la fiche d'un projet.
/// </summary>
public static class GitBranchReader
{
    private const string RefPrefix = "ref: refs/heads/";
    private const string GitDirPrefix = "gitdir:";
    private const int ShortHashLength = 7;

    /// <summary>
    /// Branche du dépôt qui contient le dossier (dépôt du dossier ou d'un dossier parent, worktree compris), ou les
    /// premiers caractères du commit quand HEAD est détaché. Null : pas de dépôt ou HEAD illisible.
    /// </summary>
    public static string? Read(string folder)
    {
        try
        {
            for (var directory = new DirectoryInfo(folder); directory is not null; directory = directory.Parent)
            {
                if (!directory.Exists)
                    continue;
                var gitDirectory = GitDirectoryOf(directory.FullName);
                if (gitDirectory is not null)
                    return BranchFromHead(Path.Combine(gitDirectory, "HEAD"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return null;
    }

    /// <summary>Dossier .git du dossier : le dossier lui-même, ou celui désigné par le fichier .git d'un worktree.</summary>
    private static string? GitDirectoryOf(string folder)
    {
        var dotGit = Path.Combine(folder, ".git");
        if (Directory.Exists(dotGit))
            return dotGit;
        if (!File.Exists(dotGit))
            return null;
        var line = File.ReadLines(dotGit).FirstOrDefault()?.Trim();
        if (line is null || !line.StartsWith(GitDirPrefix, StringComparison.Ordinal))
            return null;
        return Path.GetFullPath(line[GitDirPrefix.Length..].Trim(), folder);
    }

    private static string? BranchFromHead(string headPath)
    {
        if (!File.Exists(headPath))
            return null;
        var head = File.ReadLines(headPath).FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(head))
            return null;
        if (head.StartsWith(RefPrefix, StringComparison.Ordinal))
            return head[RefPrefix.Length..];
        return head.Length >= ShortHashLength ? head[..ShortHashLength] : head;
    }
}
