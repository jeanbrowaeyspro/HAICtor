using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;

namespace HAICtor.Core.Storage;

/// <summary>
/// Suit des fichiers écrits par un autre processus : relus dès que Windows signale une écriture (FileSystemWatcher)
/// et à intervalle régulier (le fichier peut ne pas exister encore, ou un signal peut se perdre).
/// Les lectures sont faites sous un verrou, sur un fil de fond, dans l'ordre même si minuterie et surveillance se croisent.
/// </summary>
public abstract class PolledFileMonitor : IDisposable
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private readonly TimeSpan _pollInterval;
    private readonly Timer _timer;
    private FolderWatcher? _watcher;
    private (string Folder, string Filter)? _watched;
    private bool _disposed;

    /// <param name="pollInterval">Intervalle de relecture ; <see cref="Timeout.InfiniteTimeSpan"/> : seulement par <see cref="Refresh"/>.</param>
    protected PolledFileMonitor(TimeSpan? pollInterval)
    {
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _timer = new Timer(_ => Refresh());
    }

    /// <summary>Lance la surveillance (première lecture aussitôt, sur un fil de fond), une fois les événements abonnés.</summary>
    public void Start()
    {
        if (_pollInterval != Timeout.InfiniteTimeSpan)
            _timer.Change(TimeSpan.Zero, _pollInterval);
    }

    /// <summary>Lit ce qui a changé et le publie ; un échec est journalisé, la lecture suivante réessaie.</summary>
    public void Refresh()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            try
            {
                var target = Target();
                // Fichier déplacé dans un autre dossier : la surveillance le suit.
                if (_watcher is not null && target != _watched)
                {
                    _watcher.Dispose();
                    _watcher = null;
                }
                if (_watcher is null && target is { } found && Directory.Exists(found.Folder))
                {
                    _watcher = Watch(found.Folder, found.Filter);
                    _watched = found;
                }
                Read();
            }
            catch (Exception exception)
            {
                Log.Error($"Lecture en échec ({GetType().Name})", exception);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _watcher?.Dispose();
            _watcher = null;
        }
        _timer.Dispose();
    }

    /// <summary>Vrai dès que le dossier suivi est surveillé.</summary>
    protected bool Watching => _watcher is not null;

    /// <summary>Dossier et filtre de noms à surveiller, ou null tant qu'ils ne sont pas connus.</summary>
    protected abstract (string Folder, string Filter)? Target();

    /// <summary>Lit les fichiers et publie ce qui a changé (appelé sous le verrou).</summary>
    protected abstract void Read();

    private FolderWatcher Watch(string folder, string filter)
    {
        var watcher = new FolderWatcher(folder, TimeSpan.Zero, filter, includeSubdirectories: false);
        watcher.Changed += (_, _) => Refresh();
        watcher.Faulted += (_, error) => ThreadPool.QueueUserWorkItem(_ => Rewatch(watcher, error));
        return watcher;
    }

    /// <summary>Surveillance interrompue (signaux perdus, dossier supprimé) : relancée par une relecture.</summary>
    private void Rewatch(FolderWatcher failed, Exception error)
    {
        lock (_lock)
        {
            if (_watcher != failed)
                return;
            Log.Warning($"Surveillance interrompue, relancée ({GetType().Name})", error);
            _watcher.Dispose();
            _watcher = null;
            Refresh();
        }
    }
}
