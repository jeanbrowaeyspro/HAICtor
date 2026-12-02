using System.IO;
using System.Windows.Threading;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Suit les sessions de l'application Claude : lecture au démarrage, à chaque changement de son dossier et à
/// intervalle régulier (sessions de HAICtor devenues inscriptibles). La lecture des fichiers se fait en arrière-plan,
/// l'espace de travail n'est modifié que sur le fil de l'interface.
/// </summary>
public sealed class ClaudeAppWatcher : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(30);

    private readonly ClaudeAppSync _sync;
    private readonly WorkspaceStore _store;
    private readonly AppSettings _settings;
    private readonly SidebarViewModel _sidebar;
    private readonly DispatcherTimer _periodic;
    private FolderWatcher? _watcher;
    private string? _watchedDirectory;
    private bool _scanning;
    private bool _pending;
    private bool _disposed;

    public ClaudeAppWatcher(WorkspaceStore store, AppSettings settings, SidebarViewModel sidebar)
    {
        _sync = new ClaudeAppSync(store);
        _store = store;
        _store.SessionRenamed += OnSessionRenamed;
        _store.SessionMoved += OnSessionMoved;
        _store.SessionArchivedChanged += OnSessionArchivedChanged;
        _settings = settings;
        _sidebar = sidebar;
        _periodic = new DispatcherTimer { Interval = Period };
        _periodic.Tick += (_, _) => Refresh();
    }

    public void Start()
    {
        _periodic.Start();
        Refresh();
    }

    /// <summary>Relit le dossier de l'application ; une lecture demandée pendant une autre est faite juste après.</summary>
    public async void Refresh()
    {
        if (_disposed)
            return;
        if (_scanning)
        {
            _pending = true;
            return;
        }
        _scanning = true;
        try
        {
            var scan = await Task.Run(_sync.Scan);
            if (_disposed)
                return;
            Watch(scan.Folder?.Directory);
            if (_sync.Apply(scan, _settings.RegisterSessionsInClaudeApp))
                _sidebar.Rebuild();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Lecture des sessions de l'application Claude en échec", ex);
        }
        finally
        {
            _scanning = false;
        }
        if (_pending)
        {
            _pending = false;
            Refresh();
        }
    }

    /// <summary>Surveille le dossier des sessions de l'application, ou plus rien s'il n'existe pas.</summary>
    private void Watch(string? directory)
    {
        if (string.Equals(_watchedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            return;
        _watcher?.Dispose();
        _watcher = null;
        _watchedDirectory = null;
        if (directory is null)
            return;
        try
        {
            // Changements regroupés : une seule lecture une seconde après le dernier, sur le fil de l'interface.
            _watcher = new FolderWatcher(directory, Delay, "local_*.json", includeSubdirectories: false);
            _watcher.Changed += (_, _) => _periodic.Dispatcher.BeginInvoke(Refresh);
            _watchedDirectory = directory;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    /// <summary>Nom changé dans HAICtor : suivi dans l'application, si HAICtor y inscrit ses sessions.</summary>
    private void OnSessionRenamed(object? sender, SessionRename rename)
    {
        if (_settings.RegisterSessionsInClaudeApp)
            _sync.Retitle(rename);
    }

    /// <summary>Session passée sur un autre dossier : l'application la reprend dans le nouveau, si HAICtor y inscrit ses sessions.</summary>
    private void OnSessionMoved(object? sender, Session session)
    {
        if (_settings.RegisterSessionsInClaudeApp)
            _sync.Refolder(session);
    }

    /// <summary>Session archivée ou restaurée : de même dans l'application, si HAICtor y inscrit ses sessions.</summary>
    private void OnSessionArchivedChanged(object? sender, Session session)
    {
        if (_settings.RegisterSessionsInClaudeApp)
            _sync.Rearchive(session);
    }

    public void Dispose()
    {
        _store.SessionRenamed -= OnSessionRenamed;
        _store.SessionMoved -= OnSessionMoved;
        _store.SessionArchivedChanged -= OnSessionArchivedChanged;
        _disposed = true;
        _periodic.Stop();
        _watcher?.Dispose();
    }
}
