using HAICtor.Core.Diff;

namespace HAICtor.Core.Sync;

/// <summary>
/// Surveille les fichiers synchronisés (dossier de config de Claude Code et réglages de HAICtor) et signale une
/// modification une fois le calme revenu : une rafale d'écritures ne déclenche qu'une synchronisation.
/// </summary>
public sealed class ConfigWatcher : IDisposable
{
    private readonly List<FolderWatcher> _watchers = [];
    private readonly TimeSpan _delay;
    private readonly Action _changed;

    /// <param name="settingsFile">Fichier de réglages de HAICtor, null pour ne pas le surveiller.</param>
    /// <param name="changed">Appelé sur un fil de travail, <paramref name="delay"/> après la dernière modification.</param>
    /// <param name="workspaceFile">Fichier de l'organisation de la barre latérale (workspace.json), null pour ne pas le surveiller.</param>
    /// <param name="sourceDirectory">Dossier de la source commune des agents, null pour ne pas le surveiller.</param>
    public ConfigWatcher(string configDirectory, string? settingsFile, TimeSpan delay, Action changed, string? workspaceFile = null,
        string? remindersFile = null, string? sourceDirectory = null)
    {
        _delay = delay;
        _changed = changed;
        if (Directory.Exists(configDirectory))
            Watch(configDirectory, "*", recursive: true, path => ConfigSelection.KeyOf(configDirectory, path) is not null);
        if (sourceDirectory is not null && Directory.Exists(sourceDirectory))
            Watch(sourceDirectory, "*", recursive: true, path => ConfigSelection.SourceKeyOf(sourceDirectory, path) is not null);
        foreach (var file in new[] { settingsFile, workspaceFile, remindersFile })
        {
            if (file is not null && Path.GetDirectoryName(file) is { } directory && Directory.Exists(directory))
            {
                var name = Path.GetFileName(file);
                Watch(directory, name, recursive: false, path => Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    private void Watch(string directory, string filter, bool recursive, Func<string, bool> accepts)
    {
        var watcher = new FolderWatcher(directory, _delay, filter, recursive, accepts);
        watcher.Changed += (_, _) => _changed();
        _watchers.Add(watcher);
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
    }
}
