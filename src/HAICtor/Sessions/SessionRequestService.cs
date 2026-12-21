using System.Windows.Threading;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Requests;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Threading;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Sessions;

/// <summary>
/// Sessions ouvertes et fermées à la demande d'autres logiciels : le dossier d'échange est lu chaque seconde en tâche
/// de fond (<see cref="SessionRequestChannel"/>), les demandes se traitent sur le fil de l'interface, comme par
/// l'utilisateur. La fenêtre n'est jamais mise au premier plan, sauf pour afficher une session ou le tableau de bord :
/// une notification Windows prévient sinon.
/// </summary>
internal sealed class SessionRequestService : ISessionRequestTarget, IDisposable
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    private readonly AppSettings _settings;
    private readonly WorkspaceStore _store;
    private readonly SidebarViewModel _sidebar;
    private readonly SessionManager _sessions;
    private readonly Dispatcher _dispatcher;
    private readonly Action<Guid, string> _notify;
    private readonly Action _bringToFront;
    private readonly VibeThreads _vibe;
    private readonly SessionRequestChannel _channel;
    private readonly WakeableLoop _loop;
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Sessions ouvertes sur demande : logiciel demandeur et dossier, pour une fermeture par dossier.</summary>
    private readonly Dictionary<Guid, (string Origin, string Folder)> _requested = [];

    private string? _lastError;

    /// <param name="notify">Notification Windows : session concernée et message.</param>
    /// <param name="bringToFront">Fenêtre principale restaurée et mise au premier plan (session ou tableau de bord affiché).</param>
    public SessionRequestService(AppPaths paths, AppSettings settings, WorkspaceStore store, SidebarViewModel sidebar,
        SessionManager sessions, Dispatcher dispatcher, string version, Action<Guid, string> notify, Action bringToFront)
    {
        _settings = settings;
        _store = store;
        _sidebar = sidebar;
        _sessions = sessions;
        _dispatcher = dispatcher;
        _notify = notify;
        _bringToFront = bringToFront;
        _vibe = new VibeThreads(paths.VibeThreadsDirectory);
        _channel = new SessionRequestChannel(paths.SessionRequestsDirectory, version, this,
            defaultOptions: () => _store.DefaultLaunchOptions());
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
        foreach (var session in sessions)
            _requested.Remove(session.Id);
        return _sidebar.ArchiveSessions(sessions);
    }, DispatcherPriority.Normal, _stopping.Token);

    /// <summary>Session désignée par identifiant, ou par titre exact (casse ignorée) ; lève si introuvable ou ambiguë.</summary>
    private Session FindCore(SessionRef reff)
    {
        if (reff.Id is { } id)
            return _store.Sessions.FirstOrDefault(s => s.Id == id)
                ?? throw new InvalidOperationException($"Session not found: {id}");
        var matches = _store.Sessions.Where(s => string.Equals(s.Name, reff.Title, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1)
            throw new InvalidOperationException($"Several sessions named: {reff.Title}");
        return matches.Count == 1
            ? matches[0]
            : throw new InvalidOperationException($"Session not found: {reff.Title}");
    }

    public OpenedSession Show(SessionRef reff) => _dispatcher.Invoke(() =>
    {
        var session = FindCore(reff);
        _sidebar.Select(session.Id);
        _bringToFront();
        return new OpenedSession(session.Id, session.Name);
    }, DispatcherPriority.Normal, _stopping.Token);

    /// <summary>Sessions de l'arbre, archivées exclues, avec le nom de leur projet et leur état montré.</summary>
    public IReadOnlyList<SessionInfo> List() => _dispatcher.Invoke(() =>
        _store.Sessions.Where(s => !s.IsArchived)
            .Select(s => new SessionInfo(s.Id, s.Name, _store.Workspace.FindProject(s.ProjectId)?.Name ?? "",
                s.ShownState().ToString()))
            .ToList(), DispatcherPriority.Normal, _stopping.Token);

    public string LastMessage(SessionRef reff) => _dispatcher.Invoke(() =>
    {
        var session = FindCore(reff);
        var entries = session.Provider == SessionProvider.Mistral
            ? VibeEntries(session)
            : TranscriptEntries.ReadFile(TranscriptPath(session));
        return entries.LastOrDefault(entry => entry.Kind == TranscriptEntryKind.Text)?.Text
            ?? throw new InvalidOperationException($"No message in session: {session.Name}");
    }, DispatcherPriority.Normal, _stopping.Token);

    /// <summary>Copie du fil d'une session Mistral ; vide sans copie (session créée hors de HAICtor).</summary>
    private IReadOnlyList<TranscriptEntry> VibeEntries(Session session) =>
        session.VibeSessionId is { Length: > 0 } vibeId ? _vibe.Read(vibeId) : [];

    /// <summary>Fichier .jsonl d'une session Claude, dans le dossier projects de son environnement.</summary>
    private string TranscriptPath(Session session)
    {
        var environment = _store.Workspace.FindEnvironment(session.EnvironmentId, out var project);
        return TranscriptLocator.Locate(TranscriptLocator.ProjectsRoot(environment?.Variables),
            project is null ? "" : WorkspaceStore.WorkingFolderOf(session, project), session.ClaudeSessionId);
    }

    public OpenedSession SendPrompt(SessionRef reff, string prompt) => _dispatcher.Invoke(() =>
    {
        var session = FindCore(reff);
        if (!_sessions.Relaunch(session, prompt))
            throw new InvalidOperationException($"Session could not be started: {session.Name}");
        return new OpenedSession(session.Id, session.Name);
    }, DispatcherPriority.Normal, _stopping.Token);

    public void ShowDashboard() => _dispatcher.Invoke(() =>
    {
        _sidebar.IsDashboardSelected = true;
        _bringToFront();
    }, DispatcherPriority.Normal, _stopping.Token);

    public void Dispose()
    {
        _stopping.Cancel();
        _loop.Dispose();
        _channel.RemoveHeartbeat();
        _stopping.Dispose();
    }
}
