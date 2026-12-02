using HAICtor.Core.Diff;
using HAICtor.Core.Prerequisites;

namespace HAICtor.Core.Chat.Input;

/// <summary>
/// Fichiers et dossiers du projet d'une session pour la mention "@", chemins relatifs avec des "/" (dossiers terminés
/// par "/"), les moins profonds d'abord. Dans un dépôt git, ceux que donne git (fichiers suivis et non suivis hors
/// .gitignore) ; sinon un parcours limité qui saute bin, obj, node_modules et .git. Liste gardée un moment par dossier.
/// </summary>
public sealed class ProjectFileIndex(GitProcess git, TimeSpan? lifetime = null)
{
    /// <summary>Nombre d'entrées lues au plus par le parcours sans git.</summary>
    public const int MaxEntries = 20000;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", ".git" };

    private readonly TimedCache<IReadOnlyList<CompletionItem>> _cache = new(lifetime ?? TimeSpan.FromSeconds(30));

    /// <summary>Index partagé par toutes les sessions.</summary>
    public static ProjectFileIndex Shared { get; } = new(new GitProcess(ExternalTools.Shared.Runner, ExternalTools.Shared.Locator));

    public Task<IReadOnlyList<CompletionItem>> GetAsync(string folder) => _cache.GetAsync(folder, () => ReadAsync(folder));

    private async Task<IReadOnlyList<CompletionItem>> ReadAsync(string folder)
    {
        if (!Directory.Exists(folder))
            return [];
        var files = await ListGitFilesAsync(folder);
        var entries = files is null ? Walk(folder) : WithFolders(files);
        return entries
            .OrderBy(path => path.TrimEnd('/').Count(c => c == '/'))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new CompletionItem(path, "", path.EndsWith('/') ? CompletionKind.Folder : CompletionKind.File))
            .ToList();
    }

    /// <summary>Fichiers du dossier donnés par git, null hors d'un dépôt ou sans git.</summary>
    private async Task<IReadOnlyList<string>?> ListGitFilesAsync(string folder)
    {
        if (!git.Exists)
            return null;
        var result = await git.RunAsync(folder, ["ls-files", "--cached", "--others", "--exclude-standard", "-z"]);
        return result.Succeeded
            ? result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : null;
    }

    /// <summary>Fichiers et tous leurs dossiers parents.</summary>
    private static IEnumerable<string> WithFolders(IReadOnlyList<string> files)
    {
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            entries.Add(file);
            for (var slash = file.IndexOf('/'); slash > 0; slash = file.IndexOf('/', slash + 1))
                entries.Add(file[..(slash + 1)]);
        }
        return entries;
    }

    /// <summary>Parcours du dossier en largeur, limité à <see cref="MaxEntries"/> entrées.</summary>
    private static List<string> Walk(string root)
    {
        var entries = new List<string>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Queue<string>([root]);
        while (pending.Count > 0 && entries.Count < MaxEntries)
        {
            var folder = pending.Dequeue();
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
            {
                var relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                if (entry is DirectoryInfo)
                {
                    if (SkippedFolders.Contains(entry.Name))
                        continue;
                    pending.Enqueue(entry.FullName);
                    relative += "/";
                }
                entries.Add(relative);
                if (entries.Count >= MaxEntries)
                    break;
            }
        }
        return entries;
    }
}
