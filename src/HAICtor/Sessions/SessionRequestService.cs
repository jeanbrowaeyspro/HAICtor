using System.Windows.Threading;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Requests;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Sessions ouvertes et fermées à la demande d'autres logiciels : le dossier d'échange est lu chaque seconde en tâche
/// de fond (<see cref="SessionRequestChannel"/>), l'ouverture et la fermeture se font sur le fil de l'interface, comme
/// par l'utilisateur. La fenêtre n'est jamais mise au premier plan : une notification Windows prévient.
/// </summary>
internal sealed class SessionRequestService : ISessionRequestTarget, IDisposable
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    private readonly AppSettings _settings;
    private readonly WorkspaceStore _store;
    private readonly SidebarViewModel _sidebar;
    private readonly Dispatcher _dispatcher;
    private readonly Action<Guid, string> _notify;
    private readonly SessionRequestChannel _channel;
    private readonly WakeableLoop _loop;
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Sessions ouvertes sur demande : logiciel demandeur et dossier, pour une fermeture par dossier.</summary>
    private readonly Dictionary<Guid, (string Origin, string Folder)> _requested = [];

    private string? _lastError;

    /// <param name="notify">Notification Windows : session concernée et message.</param>
    public SessionRequestService(AppPaths paths, AppSettings settings, WorkspaceStore store, SidebarViewModel sidebar,
        Dispatcher dispatcher, string version, Action<Guid, string> notify)
    {
        _settings = settings;
        _store = store;
        _sidebar = sidebar;
        _dispatcher = dispatcher;
        _notify = notify;
        _channel = new SessionRequestChannel(paths.SessionRequestsDirectory, version, this);
        _loop = new WakeableLoop(_ => Task.FromResult(Step()), TimeSpan.FromSeconds(2));
    }

    /// <summary>Crée le dossier d'échange et lance la lecture des demandes.</summary>
    public void Start()
    {
        try
        {
            Directory.CreateDirectory(_channel.Directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Dossier des demandes de session impossible à créer", exception);
        }
        _loop.Start();
    }

    private TimeSpan Step()
    {
        try
        {
            _channel.Step(_settings.AcceptSessionRequests);
            _lastError = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // Même erreur à chaque seconde (dossier inaccessible) : journalisée une fois.
            if (exception.Message != _lastError)
                Log.Warning("Lecture des demandes de session en échec", exception);
            _lastError = exception.Message;
        }
        return Period;
    }

    public OpenedSession Open(SessionOpenRequest request) => _dispatcher.Invoke(() =>
    {
        var (project, environment) = PlaceFor(request.Folder);
        SessionOptions? options = null;
        if (request.Model.Length > 0 || request.Effort.Length > 0)
        {
            var chosen = _store.LaunchOptionsOf(environment);
            options = chosen with
            {
                Model = request.Model.Length > 0 ? request.Model : chosen.Model,
                Effort = request.Effort.Length > 0 ? request.Effort : chosen.Effort,
            };
        }
        var session = _sidebar.StartNewSession(project, environment, request.Title, request.Prompt, options: options);
        _requested[session.Id] = (request.Origin, request.Folder);
        _notify(session.Id, request.Machine.Length > 0
            ? Localizer.Instance.Format("Agent started for {0} (requested from {1})", project.Name, request.Machine)
            : Localizer.Instance.Format("Agent started for {0}", project.Name));
        return new OpenedSession(session.Id, session.Name);
    }, DispatcherPriority.Normal, _stopping.Token);

    /// <summary>Premier projet du dossier (casse ignorée) et son premier environnement, sinon projet créé (<see cref="ClaudeAppSync.AddNewProject"/>).</summary>
    private (Project Project, EnvironmentProfile Environment) PlaceFor(string folder)
    {
        if (_store.ProjectOfFolder(folder) is { } project)
            return (project, project.Environments[0]);
        var created = ClaudeAppSync.AddNewProject(_store, folder, "");
        return (created, created.Environments[0]);
    }

    public int Close(Guid? sessionId, string? folder, string origin) => _dispatcher.Invoke(() =>
    {
        var sessions = _store.Sessions.Where(s => s.State != SessionState.Ended
            && (sessionId is { } id
                ? s.Id == id
                : _requested.TryGetValue(s.Id, out var asked) && folder is not null
                    && string.Equals(asked.Origin, origin, StringComparison.OrdinalIgnoreCase) && FolderPath.AreSame(asked.Folder, folder)))
            .ToList();
        foreach (var session in sessions)
        {
            _sidebar.StopSession(session);
            _requested.Remove(session.Id);
        }
        return sessions.Count;
    }, DispatcherPriority.Normal, _stopping.Token);

    /// <summary>Archive les sessions demandées, arrêtées d'abord si elles tournent (comme le menu "Archive" de l'arbre).</summary>
    public int Archive(IReadOnlyList<Guid> sessionIds) => _dispatcher.Invoke(() =>
    {
        var sessions = new List<Session>();
        foreach (var id in sessionIds)
        {
            var session = _store.Sessions.FirstOrDefault(s => s.Id == id)
                ?? throw new InvalidOperationException($"Session not found: {id}");
            sessions.Add(session);
        }
        var archived = 0;
        foreach (var session in sessions)
        {
            if (session.State != SessionState.Ended)
                _sidebar.StopSession(session);
            if (!session.IsArchived)
            {
                _store.SetArchived(session, true);
                archived++;
            }
            _requested.Remove(session.Id);
        }
        return archived;
    }, DispatcherPriority.Normal, _stopping.Token);

    public void Dispose()
    {
        _stopping.Cancel();
        _loop.Dispose();
        _channel.RemoveHeartbeat();
        _stopping.Dispose();
    }
}
