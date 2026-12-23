using HAICtor.Core.Providers.Common;

namespace HAICtor.Core.Sync;

/// <summary>
/// Ce qui est synchronisé. Dans le dépôt, le dossier de config de Claude Code est rangé sous "claude/" et les réglages
/// partagés de HAICtor dans "haictor/settings.json", à côté de la source commune des agents ("haictor/HAICtor.md",
/// "haictor/rules/", "haictor/memory/" et "haictor/plugins.json"). Liste blanche : rien d'autre du dossier de config n'est jamais lu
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

    /// <summary>Dossier de config de Claude Code, dans le dépôt et sur le poste.</summary>
    private static readonly SyncedFolder Claude = new(ClaudePrefix, Files, Directories);

    /// <summary>Source commune des agents (%USERPROFILE%\.haictor) : consignes, règles, mémoire et choix des plugins.</summary>
    private static readonly SyncedFolder Source = new("haictor/", [CommonSource.InstructionsName, CommonSource.ChoicesName],
        [CommonSource.RulesName, CommonSource.MemoryName]);

    /// <summary>Dossiers synchronisés de ce poste ; <paramref name="sourceDirectory"/> null : sans la source commune.</summary>
    private static IEnumerable<(SyncedFolder Folder, string Directory)> Folders(string configDirectory, string? sourceDirectory)
    {
        yield return (Claude, configDirectory);
        if (sourceDirectory is not null)
            yield return (Source, sourceDirectory);
    }

    /// <summary>Clé du dépôt ("claude/skills/x/SKILL.md") d'un fichier du dossier de config, null s'il n'est pas synchronisé.</summary>
    public static string? KeyOf(string configDirectory, string fullPath) => Claude.KeyOf(configDirectory, fullPath);

    /// <summary>Clé du dépôt ("haictor/HAICtor.md") d'un fichier de la source commune, null s'il n'est pas synchronisé.</summary>
    public static string? SourceKeyOf(string sourceDirectory, string fullPath) => Source.KeyOf(sourceDirectory, fullPath);

    /// <summary>Clé synchronisable : un fichier des listes blanches, ou un document de HAICtor.</summary>
    public static bool IsSyncedKey(string key) => IsHaictorDocumentKey(key) || Claude.Contains(key) || Source.Contains(key);

    /// <summary>Chemin local d'une clé "claude/..." ou d'un fichier de la source commune, null pour une autre clé.</summary>
    public static string? LocalPath(string configDirectory, string key, string? sourceDirectory = null) =>
        Folders(configDirectory, sourceDirectory).Select(f => f.Folder.LocalPath(f.Directory, key)).FirstOrDefault(p => p is not null);

    /// <summary>
    /// Fichiers candidats du dossier de config et de la source commune (clé, chemin complet) : listes blanches, sans les
    /// dossiers ignorés, les liens symboliques ni les fichiers trop gros. Le contrôle des secrets se fait ensuite, sur le contenu.
    /// </summary>
    public static IEnumerable<(string Key, string FullPath)> Enumerate(string configDirectory, string? sourceDirectory = null) =>
        Folders(configDirectory, sourceDirectory).SelectMany(f => f.Folder.Enumerate(f.Directory));

    internal static bool IsSkippedDirectory(string name) => SkippedDirectories.Contains(name);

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

    internal static bool IsCandidate(FileInfo file) =>
        file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length <= MaxFileSize;
}
