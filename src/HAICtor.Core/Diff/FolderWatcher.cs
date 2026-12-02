namespace HAICtor.Core.Diff;

/// <summary>
/// Surveille un dossier (FileSystemWatcher) : <see cref="Changed"/> est levé sur un fil de fond une seule fois par
/// rafale d'écritures, après <c>delay</c> sans nouveau signal. Base commune de toutes les surveillances de dossier.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly TimeSpan _delay;
    private readonly Func<string, bool>? _accepts;
    private bool _disposed;

    /// <param name="filter">Fichiers suivis (ex. "*.md"), tous par défaut.</param>
    /// <param name="includeSubdirectories">Sous-dossiers suivis aussi.</param>
    /// <param name="accepts">Chemins complets qui comptent (ancien et nouveau chemin d'un renommage), tous par défaut.</param>
    public FolderWatcher(string folder, TimeSpan delay, string filter = "*.*", bool includeSubdirectories = true,
        Func<string, bool>? accepts = null)
    {
        _delay = delay;
        _accepts = accepts;
        _timer = new Timer(_ => Raise());
        _watcher = new FileSystemWatcher(folder, filter)
        {
            IncludeSubdirectories = includeSubdirectories,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Changed += OnEvent;
        _watcher.Created += OnEvent;
        _watcher.Deleted += OnEvent;
        _watcher.Renamed += OnEvent;
        _watcher.Error += OnError;
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Le contenu du dossier a changé (fil de fond, après la temporisation).</summary>
    public event EventHandler? Changed;

    /// <summary>La surveillance est interrompue (signaux perdus, dossier supprimé) : levé avant la relecture complète.</summary>
    public event EventHandler<Exception>? Faulted;

    public void Dispose()
    {
        _disposed = true;
        _watcher.Dispose();
        _timer.Dispose();
    }

    /// <summary>Relance la temporisation : <see cref="Changed"/> sera levé après le délai, sans nouveau signal.</summary>
    public void Schedule()
    {
        if (_disposed)
            return;
        try
        {
            _timer.Change(_delay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Signal arrivé pendant la libération : plus rien à relire.
        }
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (_accepts is null || _accepts(e.FullPath) || (e is RenamedEventArgs renamed && _accepts(renamed.OldFullPath)))
            Schedule();
    }

    // Signaux perdus (tampon plein) : une relecture complète les rattrape.
    private void OnError(object sender, ErrorEventArgs e)
    {
        if (!_disposed)
            Faulted?.Invoke(this, e.GetException());
        Schedule();
    }

    private void Raise()
    {
        if (!_disposed)
            Changed?.Invoke(this, EventArgs.Empty);
    }
}
