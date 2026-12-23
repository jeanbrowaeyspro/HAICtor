using System.Security.Cryptography;
using HAICtor.Core.Diagnostics;

namespace HAICtor.Core.Sync;

/// <summary>Bilan d'une synchronisation, clés du dépôt ("claude/CLAUDE.md", "haictor/settings.json").</summary>
public sealed record SyncReport(
    bool Succeeded,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> ExcludedSecrets,
    string? BackupDirectory,
    string? Error)
{
    public static SyncReport Failed(string error) => new(false, [], [], null, error);
}

/// <summary>
/// Synchronise le dossier de config de Claude Code et les réglages partagés de HAICtor avec le clone de travail du
/// dépôt, puis publie. Le dossier de config n'est jamais un dépôt git : seuls les fichiers de la liste blanche sont
/// copiés, dans un sens ou dans l'autre. Tout fichier local remplacé ou supprimé est d'abord sauvegardé dans un
/// dossier horodaté. Un fichier qui contient un secret n'est jamais copié dans le dépôt, il est signalé.
/// </summary>
/// <param name="exportSettings">Réglages partagés de HAICtor à envoyer, null pour ne pas les synchroniser.</param>
/// <param name="importSettings">Applique des réglages reçus, rend faux s'ils sont illisibles.</param>
/// <param name="sourceDirectory">Dossier de la source commune des agents, null pour ne pas la synchroniser.</param>
public sealed class ConfigSynchronizer(
    ISyncRepository repository,
    string configDirectory,
    string syncDirectory,
    Func<byte[]>? exportSettings = null,
    Func<byte[], bool>? importSettings = null,
    Func<DateTime>? clock = null,
    Func<byte[]>? exportWorkspace = null,
    Func<byte[], bool>? importWorkspace = null,
    Func<byte[]>? exportReminders = null,
    Func<byte[], bool>? importReminders = null,
    string? sourceDirectory = null)
{
    private readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);

    /// <summary>Documents de HAICtor synchronisés avec le dossier de config : réglages partagés, organisation de la barre latérale, rappels.</summary>
    private readonly List<(string Key, Func<byte[]> Export, Func<byte[], bool> Import)> _documents = Documents(
        exportSettings, importSettings, exportWorkspace, importWorkspace, exportReminders, importReminders);

    private static List<(string, Func<byte[]>, Func<byte[], bool>)> Documents(
        Func<byte[]>? exportSettings, Func<byte[], bool>? importSettings, Func<byte[]>? exportWorkspace, Func<byte[], bool>? importWorkspace,
        Func<byte[]>? exportReminders, Func<byte[], bool>? importReminders)
    {
        var documents = new List<(string, Func<byte[]>, Func<byte[], bool>)>();
        if (exportSettings is not null)
            documents.Add((ConfigSelection.HaictorSettingsKey, exportSettings, importSettings ?? (_ => false)));
        if (exportWorkspace is not null)
            documents.Add((ConfigSelection.HaictorWorkspaceKey, exportWorkspace, importWorkspace ?? (_ => false)));
        if (exportReminders is not null)
            documents.Add((ConfigSelection.HaictorRemindersKey, exportReminders, importReminders ?? (_ => false)));
        return documents;
    }

    private bool IsDocument(string key) => _documents.Any(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Documents rangés sous "haic/" avant le renommage en HAICtor : déplacés sous "haictor/" dans le clone (supprimés
    /// si le nouveau existe déjà), base reportée sur la nouvelle clé. Publiés avec le reste de la synchronisation.
    /// </summary>
    private void MigrateLegacyDocuments(SyncState state)
    {
        foreach (var key in ConfigSelection.HaictorDocumentKeys)
        {
            var legacy = ConfigSelection.LegacyKey(key);
            var legacyPath = RepositoryPath(legacy);
            if (File.Exists(legacyPath))
            {
                var path = RepositoryPath(key);
                if (File.Exists(path))
                    File.Delete(legacyPath);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.Move(legacyPath, path);
                }
            }
            if (state.Base.Remove(legacy, out var hash))
                state.Base.TryAdd(key, hash);
        }
        var legacyFolder = Path.Combine(repository.Directory, ConfigSelection.LegacyHaictorFolder);
        if (Directory.Exists(legacyFolder) && !Directory.EnumerateFileSystemEntries(legacyFolder).Any())
            Directory.Delete(legacyFolder);
    }

    public string BackupRoot => Path.Combine(syncDirectory, "backups");

    /// <summary>Synchronise et met à jour <paramref name="state"/> (base, conflits, dernière synchronisation).</summary>
    public async Task<SyncReport> RunAsync(SyncState state, CancellationToken cancellation = default)
    {
        using var timing = Log.Time("Synchronisation de la configuration");
        if (state.Repository is null)
            return SyncReport.Failed("No repository chosen.");
        var update = await repository.UpdateAsync(state.Repository, cancellation).ConfigureAwait(false);
        if (!update.Succeeded)
            return SyncReport.Failed(update.Error ?? "");
        try
        {
            MigrateLegacyDocuments(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Synchronisation de la configuration : documents \"haic/\" du dépôt non repris", ex);
        }

        var excluded = new List<string>();
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = ReadLocal(excluded, skipped);
        var remote = ReadRemote(excluded, skipped);
        var baseline = state.Base.Count == 0 ? null : state.Base;
        var plan = SyncPlanner.Plan(Hashes(local), Hashes(remote), baseline, skipped);

        var now = _clock();
        string? backup = null;
        var conflicts = new List<string>();
        foreach (var action in plan)
        {
            try
            {
                Apply(action);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fichier verrouillé ou protégé : les autres sont synchronisés, celui-ci garde sa base et sera repris.
                Log.Warning($"Synchronisation de la configuration : {action.Key} non synchronisé", ex);
                skipped.Add(action.Key);
            }
        }

        var publish = await repository.PublishAsync($"Synchronisation HAICtor {now:yyyyMMdd_HHmm}", cancellation).ConfigureAwait(false);
        state.Conflicts = conflicts;
        if (publish.Succeeded)
        {
            // Lu avant de fixer les fichiers gardés : un fichier du dépôt devenu illisible garde aussi sa base.
            var published = Hashes(ReadRemote([], skipped));
            var kept = new HashSet<string>(conflicts.Concat(skipped), StringComparer.OrdinalIgnoreCase);
            var newBase = published
                .Where(e => !kept.Contains(e.Key))
                .ToDictionary(StringComparer.OrdinalIgnoreCase);
            foreach (var key in kept.Where(state.Base.ContainsKey))
                newBase[key] = state.Base[key];
            state.Base = newBase;
            state.LastSync = now;
        }
        return new SyncReport(publish.Succeeded, conflicts, excluded.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            backup, publish.Error);

        void Apply(SyncAction action)
        {
            switch (action.Kind)
            {
                case SyncActionKind.Push:
                    WriteFile(RepositoryPath(action.Key), local[action.Key]);
                    break;
                case SyncActionKind.DeleteRemote:
                    File.Delete(RepositoryPath(action.Key));
                    break;
                case SyncActionKind.Pull:
                    backup = BackUp(action.Key, local, now) ?? backup;
                    if (!WriteLocal(action.Key, remote[action.Key]))
                        excluded.Add(action.Key);
                    break;
                case SyncActionKind.DeleteLocal:
                    backup = BackUp(action.Key, local, now) ?? backup;
                    if (ConfigSelection.LocalPath(configDirectory, action.Key, sourceDirectory) is { } path)
                        File.Delete(path);
                    break;
                case SyncActionKind.Conflict:
                    conflicts.Add(action.Key);
                    break;
            }
        }
    }

    /// <summary>
    /// Un fichier local a changé depuis la dernière synchronisation (sans accès au dépôt) : évite une synchronisation
    /// inutile quand seuls des fichiers non synchronisés, ou des réglages propres au poste, ont bougé.
    /// </summary>
    public bool HasLocalChanges(SyncState state)
    {
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = Hashes(ReadLocal([], skipped));
        var baseline = state.Base.Where(e => !skipped.Contains(e.Key) && IsSynced(e.Key));
        return local.Count != baseline.Count() || local.Any(e => state.Base.GetValueOrDefault(e.Key) != e.Value);
    }

    /// <summary>
    /// Règle les conflits en cours : la version locale (<paramref name="keepLocal"/>) ou celle du dépôt l'emporte à la
    /// prochaine synchronisation. La version locale remplacée est sauvegardée comme toujours.
    /// </summary>
    public void ResolveConflicts(SyncState state, bool keepLocal)
    {
        var local = Hashes(ReadLocal([], []));
        var remote = Hashes(ReadRemote([], []));
        foreach (var key in state.Conflicts)
        {
            // La base prend la valeur du côté qui doit perdre : seul l'autre côté apparaît alors comme modifié.
            var loser = keepLocal ? remote.GetValueOrDefault(key) : local.GetValueOrDefault(key);
            if (loser is null)
                state.Base.Remove(key);
            else
                state.Base[key] = loser;
        }
        state.Conflicts = [];
    }

    private Dictionary<string, byte[]> ReadLocal(List<string> excluded, HashSet<string> skipped)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, path) in ConfigSelection.Enumerate(configDirectory, sourceDirectory))
        {
            byte[] content;
            try
            {
                content = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(key);
                continue;
            }
            Add(files, key, content, excluded, skipped);
        }
        foreach (var document in _documents)
            Add(files, document.Key, document.Export(), excluded, skipped);
        return files;
    }

    /// <summary>Clé synchronisée par ce poste : document exporté, ou fichier qui a une place locale.</summary>
    private bool IsSynced(string key) => ConfigSelection.IsSyncedKey(key)
        && (ConfigSelection.IsHaictorDocumentKey(key) ? IsDocument(key) : ConfigSelection.LocalPath(configDirectory, key, sourceDirectory) is not null);

    /// <summary>Fichiers synchronisables du clone ; un fichier du dépôt qui contient un secret en est retiré.</summary>
    private Dictionary<string, byte[]> ReadRemote(List<string> excluded, HashSet<string> skipped)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var root = new DirectoryInfo(repository.Directory);
        if (!root.Exists)
            return files;
        foreach (var file in ConfigSelection.EnumerateTree(root))
        {
            var key = Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/');
            byte[] content;
            try
            {
                content = File.ReadAllBytes(file.FullName);
                if (SecretScanner.IsSecret(file.Name, content))
                {
                    file.Delete();
                    excluded.Add(key);
                    skipped.Add(key);
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Comme pour un fichier local : ce fichier n'est ni copié ni effacé à cette synchronisation.
                skipped.Add(key);
                continue;
            }
            if (IsSynced(key))
                files[key] = content;
        }
        return files;
    }

    private static void Add(Dictionary<string, byte[]> files, string key, byte[] content, List<string> excluded, HashSet<string> skipped)
    {
        if (SecretScanner.IsSecret(key, content))
        {
            excluded.Add(key);
            skipped.Add(key);
            return;
        }
        files[key] = content;
    }

    private static Dictionary<string, string> Hashes(Dictionary<string, byte[]> files) =>
        files.ToDictionary(e => e.Key, e => Convert.ToHexString(SHA256.HashData(e.Value)), StringComparer.OrdinalIgnoreCase);

    private string RepositoryPath(string key) => Path.Combine(repository.Directory, key.Replace('/', Path.DirectorySeparatorChar));

    private static void WriteFile(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    private bool WriteLocal(string key, byte[] content)
    {
        if (ConfigSelection.IsHaictorDocumentKey(key))
            return _documents.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Import?.Invoke(content) ?? false;
        WriteFile(ConfigSelection.LocalPath(configDirectory, key, sourceDirectory)!, content);
        return true;
    }

    /// <summary>Sauvegarde la version locale d'un fichier avant de la remplacer ; rend le dossier de sauvegarde.</summary>
    private string? BackUp(string key, Dictionary<string, byte[]> local, DateTime now)
    {
        if (!local.TryGetValue(key, out var content))
            return null;
        var directory = Path.Combine(BackupRoot, now.ToString("yyyyMMdd_HHmm"));
        WriteFile(Path.Combine(directory, key.Replace('/', Path.DirectorySeparatorChar)), content);
        return directory;
    }
}
