namespace HAICtor.Core.Sync;

/// <summary>
/// Ce qui est synchronisé. Dans le dépôt, le dossier de config de Claude Code est rangé sous "claude/" et les réglages
/// partagés de HAICtor dans "haictor/settings.json". Liste blanche : rien d'autre du dossier de config n'est jamais lu
/// (.credentials.json, projects, caches, plugins, todos, statsig, shell-snapshots...).
/// </summary>
public static class ConfigSelection
{
    public const string ClaudePrefix = "claude/";

    public const string HaictorSettingsKey = "haictor/settings.json";

    /// <summary>Organisation de la barre latérale (groupes, projets, environnements) : workspace.json.</summary>
    public const string HaictorWorkspaceKey = "haictor/workspace.json";

    /// <summary>Rappels de HAICtor (définitions seulement, sans l'état d'échéance propre à chaque poste) : reminders.json.</summary>
    public const string HaictorRemindersKey = "haictor/reminders.json";

    /// <summary>Documents de HAICtor du dépôt.</summary>
    public static readonly IReadOnlyList<string> HaictorDocumentKeys = [HaictorSettingsKey, HaictorWorkspaceKey, HaictorRemindersKey];

    public static bool IsHaictorDocumentKey(string key) => HaictorDocumentKeys.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Dossier des documents de HAICtor dans le dépôt avant le renommage, repris par la synchronisation.</summary>
    public const string LegacyHaictorFolder = "haic";

    /// <summary>Clé d'avant le renommage d'un document de HAICtor ("haic/settings.json").</summary>
    public static string LegacyKey(string key) => LegacyHaictorFolder + key[key.IndexOf('/')..];

    /// <summary>Fichiers synchronisés à la racine du dossier de config de Claude Code.</summary>
    public static readonly IReadOnlyList<string> Files = ["CLAUDE.md", "settings.json"];

    /// <summary>Dossiers synchronisés (avec leur contenu) à la racine du dossier de config de Claude Code.</summary>
    public static readonly IReadOnlyList<string> Directories = ["commands", "skills", "agents", "output-styles", "rules"];

    /// <summary>Dossiers jamais parcourus, où qu'ils soient : dépôts, dépendances, caches.</summary>
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "__pycache__", ".venv", "venv", "cache", ".cache",
    };

    /// <summary>Au-delà, un fichier n'est pas synchronisé (ce ne sont pas des réglages).</summary>
    public const long MaxFileSize = 5 * 1024 * 1024;

    /// <summary>Clé du dépôt ("claude/skills/x/SKILL.md") d'un fichier du dossier de config, null s'il n'est pas synchronisé.</summary>
    public static string? KeyOf(string configDirectory, string fullPath)
    {
        var relative = Path.GetRelativePath(configDirectory, fullPath).Replace('\\', '/');
        return IsClaudeRelativePath(relative) ? ClaudePrefix + relative : null;
    }

    /// <summary>Clé synchronisable : un fichier de la liste blanche, ou les réglages partagés de HAICtor.</summary>
    public static bool IsSyncedKey(string key) =>
        IsHaictorDocumentKey(key)
        || key.StartsWith(ClaudePrefix, StringComparison.OrdinalIgnoreCase) && IsClaudeRelativePath(key[ClaudePrefix.Length..]);

    /// <summary>Chemin local d'une clé "claude/...", null pour une autre clé.</summary>
    public static string? LocalPath(string configDirectory, string key) =>
        key.StartsWith(ClaudePrefix, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(configDirectory, key[ClaudePrefix.Length..].Replace('/', Path.DirectorySeparatorChar))
            : null;

    private static bool IsClaudeRelativePath(string relative)
    {
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return false;
        var parts = relative.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".."))
            return false;
        if (parts.Length == 1)
            return Files.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
        return Directories.Contains(parts[0], StringComparer.OrdinalIgnoreCase)
            && !parts[1..^1].Any(SkippedDirectories.Contains);
    }

    /// <summary>
    /// Fichiers candidats du dossier de config (clé, chemin complet) : liste blanche, sans les dossiers ignorés, les
    /// liens symboliques ni les fichiers trop gros. Le contrôle des secrets se fait ensuite, sur le contenu.
    /// </summary>
    public static IEnumerable<(string Key, string FullPath)> Enumerate(string configDirectory)
    {
        if (!Directory.Exists(configDirectory))
            yield break;
        foreach (var name in Files)
        {
            var file = new FileInfo(Path.Combine(configDirectory, name));
            if (IsCandidate(file))
                yield return (ClaudePrefix + name, file.FullName);
        }
        foreach (var name in Directories)
        {
            var directory = new DirectoryInfo(Path.Combine(configDirectory, name));
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            foreach (var file in EnumerateTree(directory))
                yield return (ClaudePrefix + Path.GetRelativePath(configDirectory, file.FullName).Replace('\\', '/'), file.FullName);
        }
    }

    /// <summary>Fichiers d'une arborescence, sans les dossiers ignorés ni les liens symboliques.</summary>
    internal static IEnumerable<FileInfo> EnumerateTree(DirectoryInfo root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            FileSystemInfo[] entries;
            try
            {
                entries = directory.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;
                if (entry is DirectoryInfo sub)
                {
                    if (!SkippedDirectories.Contains(sub.Name))
                        pending.Push(sub);
                }
                else if (entry is FileInfo file && IsCandidate(file))
                {
                    yield return file;
                }
            }
        }
    }

    private static bool IsCandidate(FileInfo file) =>
        file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length <= MaxFileSize;
}
