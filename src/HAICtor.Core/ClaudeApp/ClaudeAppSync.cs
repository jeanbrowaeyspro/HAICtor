using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.ClaudeApp;

/// <summary>Lecture du dossier de l'application Claude, faite hors du fil de l'interface.</summary>
/// <param name="Folder">Dossier des sessions de l'application, null si elle n'en a pas.</param>
/// <param name="Sessions">Toutes les sessions de l'application, archivées comprises.</param>
/// <param name="WithTranscript">Sessions dont le fichier .jsonl existe, archivées comprises (identifiants de l'application).</param>
/// <param name="NewBridges">
/// Session Remote Control (session_...) ouverte en dernier par Claude Code, par identifiant de l'application, pour
/// les sessions dont le fichier ne la rattache pas encore.
/// </param>
public sealed record ClaudeAppScan(
    ClaudeAppFolder? Folder,
    IReadOnlyList<ClaudeAppSession> Sessions,
    IReadOnlySet<string> WithTranscript,
    IReadOnlyDictionary<string, string> NewBridges);

/// <summary>
/// Sessions partagées entre HAICtor et l'onglet Code de l'application Claude. Les sessions de l'application
/// apparaissent dans la barre latérale (dans le projet du même dossier, sinon dans le groupe "Non classées", les
/// archivées dans la rubrique "Archivées") et les
/// sessions de HAICtor sont inscrites dans l'application. Le lien entre les deux est gardé dans sessions.json.
/// </summary>
public sealed class ClaudeAppSync
{
    private readonly WorkspaceStore _store;
    private readonly string? _appRoot;
    private readonly string _projectsRoot;
    // Fin des fichiers .jsonl des sessions de l'application, relue seulement quand ils changent.
    private readonly FileReadCache<TranscriptTail> _tails = new(TranscriptTail.Read);
    // Écrit par la lecture en arrière-plan, lu sur le fil de l'interface (Retitle, Refolder).
    private volatile ClaudeAppFolder? _folder;

    /// <param name="appRoot">Dossier de données de l'application ; par défaut <see cref="ClaudeAppFolder.DefaultRoot"/>.</param>
    /// <param name="projectsRoot">Dossier des fichiers .jsonl lus par l'application ; par défaut celui de %USERPROFILE%\.claude.</param>
    public ClaudeAppSync(WorkspaceStore store, string? appRoot = null, string? projectsRoot = null)
    {
        _store = store;
        _appRoot = appRoot;
        _projectsRoot = projectsRoot ?? Path.Combine(TranscriptLocator.DefaultConfigDirectory, "projects");
    }

    /// <summary>Lit les sessions de l'application ; sans accès à l'espace de travail, donc appelable en arrière-plan.</summary>
    public ClaudeAppScan Scan()
    {
        var found = ClaudeAppFolder.Find(_appRoot);
        // Même dossier que la fois précédente : le cache des fichiers déjà lus est gardé.
        if (found is null || _folder is null || !string.Equals(found.Directory, _folder.Directory, StringComparison.OrdinalIgnoreCase))
            _folder = found;
        if (_folder is null)
        {
            LogOnce(ref _lastScanLog, DescribeRoot());
            return new(null, [], new HashSet<string>(), new Dictionary<string, string>());
        }
        var sessions = _folder.ReadAll();
        HashSet<string> withTranscript = [];
        HashSet<string> transcripts = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> newBridges = [];
        foreach (var session in sessions)
        {
            var transcript = new FileInfo(TranscriptLocator.Locate(_projectsRoot, session.Cwd, session.CliSessionId));
            if (!transcript.Exists)
                continue;
            withTranscript.Add(session.AppSessionId);
            transcripts.Add(transcript.FullName);
            if (_tails.Get(transcript).BridgeSessionId is { } bridge && bridge != session.BridgeSessionId)
                newBridges[session.AppSessionId] = bridge;
        }
        _tails.KeepOnly(transcripts);
        LogOnce(ref _lastScanLog, $"Dossier lu : {_folder.Directory}. {sessions.Count} session(s) de l'application, "
            + $"{withTranscript.Count} avec fichier .jsonl dans {_projectsRoot}.");
        return new(_folder, sessions, withTranscript, newBridges);
    }

    /// <summary>Ce que HAICtor trouve (ou non) dans le dossier de données de l'application, quand aucune session Code n'est lisible.</summary>
    private string DescribeRoot()
    {
        var root = _appRoot ?? ClaudeAppFolder.DefaultRoot;
        try
        {
            if (!Directory.Exists(root))
                return $"Aucune session lue : dossier de l'application absent ({root}).";
            var parts = new DirectoryInfo(root).EnumerateDirectories("claude_*").Select(d =>
                $"{d.Name} (claude-code-sessions : {(Directory.Exists(Path.Combine(d.FullName, "claude-code-sessions")) ? "présent" : "absent")}, "
                + $"local-agent-mode-sessions : {(Directory.Exists(Path.Combine(d.FullName, "local-agent-mode-sessions")) ? "présent" : "absent")})").ToList();
            return $"Aucune session Code lisible dans {root}. Sous-dossiers : {(parts.Count == 0 ? "aucun claude_*" : string.Join(", ", parts))}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Aucune session lue : dossier de l'application illisible ({root}) : {ex.Message}";
        }
    }

    private string? _lastScanLog;
    private string? _lastImportLog;

    /// <summary>Écrit au journal seulement si le message a changé depuis la dernière fois (lecture toutes les 30 s).</summary>
    private static void LogOnce(ref string? last, string message)
    {
        if (message == last)
            return;
        last = message;
        Log.Info(message);
    }

    /// <summary>
    /// Reprend dans HAICtor les sessions de l'application qu'il ne connaît pas, puis inscrit dans l'application les
    /// sessions de HAICtor qui n'y sont pas et leur rattache leur session Remote Control (si <paramref name="register"/>).
    /// À appeler sur le fil de l'interface.
    /// </summary>
    /// <returns>Vrai si des sessions ont été ajoutées à la barre latérale ou si "Non classées" a été rangé.</returns>
    public bool Apply(ClaudeAppScan scan, bool register)
    {
        var imported = Import(scan) | Tidy();
        if (register && scan.Folder is not null)
        {
            Register(scan);
            LinkBridgeSessions(scan);
            RetitleAutomatic(scan);
            RefolderMoved(scan);
        }
        return imported;
    }

    /// <summary>
    /// Session de HAICtor passée sur un autre dossier de travail, son historique y étant déjà : l'application la reprend
    /// dans ce dossier. Rien avant la première lecture du dossier de l'application. À appeler sur le fil de l'interface.
    /// </summary>
    public bool Refolder(Session session) => Refolder(_folder, session);

    private bool Refolder(ClaudeAppFolder? folder, Session session) =>
        folder is not null && session.AppSessionId is { } appSessionId && session.PendingMoveFrom is null
        && _store.Workspace.FindEnvironment(session.EnvironmentId, out var project) is not null
        && project is { FreeSessionsGroup: null }
        && folder.Update(appSessionId, root => root["cwd"] = project.Folder);

    /// <summary>Sessions de HAICtor liées à une session de l'application Claude, par identifiant de l'application.</summary>
    private Dictionary<string, Session> SessionsByAppId() =>
        _store.Sessions.Where(s => s.AppSessionId is not null).GroupBy(s => s.AppSessionId!).ToDictionary(g => g.Key, g => g.First());

    /// <summary>Sessions déplacées pendant que HAICtor ne pouvait pas mettre l'application à jour (avant sa première lecture).</summary>
    private void RefolderMoved(ClaudeAppScan scan)
    {
        var byAppId = SessionsByAppId();
        foreach (var app in scan.Sessions)
        {
            if (byAppId.TryGetValue(app.AppSessionId, out var session) && session.PendingMoveFrom is null
                && _store.Workspace.FindEnvironment(session.EnvironmentId, out var project) is not null
                && project is { FreeSessionsGroup: null } && !FolderPath.AreSame(app.Cwd, project.Folder)
                && File.Exists(TranscriptLocator.Expected(_projectsRoot, project.Folder, app.CliSessionId)))
                Refolder(scan.Folder, session);
        }
    }

    /// <summary>
    /// Nom de la session changé dans HAICtor : l'application Claude affiche le même, sauf si son titre y a été changé
    /// entre-temps. Rien avant la première lecture du dossier de l'application. À appeler sur le fil de l'interface.
    /// </summary>
    public bool Retitle(SessionRename rename) =>
        _folder is { } folder
        && folder.ReadAll().FirstOrDefault(app => app.AppSessionId == rename.Session.AppSessionId)?.Title == rename.OldName
        && Retitle(folder, rename.Session);

    /// <summary>
    /// Session archivée ou restaurée dans HAICtor : archivée ou restaurée de même dans l'application Claude. Rien avant la
    /// première lecture du dossier de l'application. À appeler sur le fil de l'interface.
    /// </summary>
    public bool Rearchive(Session session) =>
        _folder is { } folder && session.AppSessionId is { } appSessionId
        && folder.Update(appSessionId, root => root["isArchived"] = session.IsArchived);

    /// <summary>Titre de l'application = nom de la session, source "user" pour un nom choisi, "auto" pour un titre de Claude.</summary>
    private static bool Retitle(ClaudeAppFolder? folder, Session session) =>
        folder is not null && session.AppSessionId is { } appSessionId
        && folder.Update(appSessionId, root =>
        {
            root["title"] = session.Name;
            root["titleSource"] = session.NameChosen ? "user" : "auto";
        });

    /// <summary>
    /// Sessions inscrites par HAICtor sous leur nom automatique ("Session du ...") et qui ont pris depuis le titre que
    /// Claude leur a donné (renommage fait avant la lecture du dossier, ou par une version précédente de HAICtor).
    /// </summary>
    private void RetitleAutomatic(ClaudeAppScan scan)
    {
        var byAppId = SessionsByAppId();
        foreach (var app in scan.Sessions)
        {
            if (SessionNames.IsAutomatic(app.Title) && byAppId.TryGetValue(app.AppSessionId, out var session) && session.Name != app.Title)
                Retitle(scan.Folder, session);
        }
    }

    private bool Import(ClaudeAppScan scan)
    {
        var byClaudeId = _store.Sessions.GroupBy(s => s.ClaudeSessionId).ToDictionary(g => g.Key, g => g.First());
        var ignored = _store.IgnoredAppSessions.ToHashSet();
        var imported = false;
        int alreadyKnown = 0, noTranscript = 0, ignoredCount = 0, added = 0;
        foreach (var app in scan.Sessions.OrderBy(s => s.CreatedAt))
        {
            if (byClaudeId.TryGetValue(app.CliSessionId, out var known))
            {
                // Session déjà dans HAICtor (lancée par lui, ou inscrite par lui) : seulement le lien.
                if (known.AppSessionId is null)
                    _store.LinkAppSession(known, app.AppSessionId);
                alreadyKnown++;
                continue;
            }
            if (!scan.WithTranscript.Contains(app.AppSessionId))
            {
                noTranscript++;
                continue;
            }
            if (ignored.Contains(app.AppSessionId))
            {
                ignoredCount++;
                continue;
            }
            added++;
            var title = app.Title.Trim();
            var (project, environment) = PlaceFor(_store, app.Cwd, title, UsesDefaultConfig);
            var name = title.Length > 0 ? title : project.Name;
            var createdAt = app.CreatedAt == DateTime.MinValue ? DateTime.Now : app.CreatedAt;
            var lastActiveAt = app.LastActivityAt == DateTime.MinValue ? createdAt : app.LastActivityAt;
            // Archivée dans l'application : reprise dans les sessions archivées. L'archivage n'est lu qu'ici, à
            // l'arrivée ; ensuite, un archivage ou une restauration dans HAICtor est reporté dans l'application (Rearchive).
            byClaudeId[app.CliSessionId] = _store.ImportAppSession(project, environment, name, app.CliSessionId,
                app.AppSessionId, createdAt, lastActiveAt, app.IsArchived);
            imported = true;
        }
        if (scan.Sessions.Count > 0)
            LogOnce(ref _lastImportLog, $"Sessions de l'application : {added} importée(s), {alreadyKnown} déjà dans HAICtor, "
                + $"{noTranscript} sans fichier .jsonl, {ignoredCount} supprimée(s) dans HAICtor.");
        return imported;
    }

    /// <summary>
    /// Projet du même dossier (dans un environnement accepté par <paramref name="accepts"/>), ou sessions libres du groupe dont c'est le dossier, sinon un projet de ce dossier créé
    /// (<see cref="AddNewProject"/>).
    /// </summary>
    public static (Project Project, EnvironmentProfile Environment) PlaceFor(WorkspaceStore store, string cwd, string title,
        Func<EnvironmentProfile, bool> accepts)
    {
        if (MatchingProject(store.Workspace.SessionProjects(), cwd, accepts) is { } match)
            return match;
        var project = AddNewProject(store, cwd, title);
        return (project, project.Environments[0]);
    }

    /// <summary>
    /// Projet du dossier, nommé d'après le dossier, créé dans le groupe du projet classé le plus proche au-dessus de
    /// lui (<see cref="NearestClassifiedAbove"/>), sinon dans "Non classées", dans le sous-groupe de sa sorte de
    /// dossier ; une session sans dossier y est nommée d'après <paramref name="title"/>.
    /// </summary>
    /// <param name="name">Nom choisi par l'utilisateur, à la place de celui du dossier.</param>
    /// <param name="classify">Faux : rangé dans "Non classées" même sous un projet classé.</param>
    public static Project AddNewProject(WorkspaceStore store, string folder, string title, string? name = null, bool classify = true)
    {
        var kind = KindOf(folder);
        if (classify && kind is null && NearestClassifiedAbove(store, folder) is { } near)
            return store.AddProject(store.Workspace.ParentGroupOf(near), name ?? LeafName(folder), folder);
        var unclassified = store.UnclassifiedGroup(Localizer.Instance["Unclassified"]);
        var group = kind is { } k ? Subgroup(store, unclassified, k) : unclassified;
        name ??= kind == UnclassifiedKind.NoFolder && title.Length > 0 ? title : LeafName(folder);
        return store.AddProject(group, name, folder);
    }

    /// <summary>
    /// Projet hors "Non classées" dont le dossier contient <paramref name="folder"/>, le plus proche ; un dossier de
    /// projet nommé "Claude" compte pour son dossier parent (dossier Claude d'une affaire). Racines de disque exclues.
    /// </summary>
    private static Project? NearestClassifiedAbove(WorkspaceStore store, string folder) =>
        store.Workspace.AllProjects()
            .Where(p => p.Folder.Length > 0 && !store.IsInUnclassified(p))
            .Select(p => (Project: p, Root: ProjectRoot(p.Folder)))
            .Where(c => !FolderPath.IsRoot(c.Root) && FolderPath.IsSameOrInside(folder, c.Root))
            .OrderByDescending(c => c.Root.Length)
            .Select(c => c.Project)
            .FirstOrDefault();

    private static string ProjectRoot(string folder)
    {
        var normalized = FolderPath.Normalize(folder);
        return string.Equals(Path.GetFileName(normalized), "Claude", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(normalized) is { Length: > 0 } parent
            ? parent
            : normalized;
    }

    /// <summary>Premier projet du même dossier qui a un environnement accepté.</summary>
    private static (Project Project, EnvironmentProfile Environment)? MatchingProject(IEnumerable<Project> candidates, string folder,
        Func<EnvironmentProfile, bool> accepts)
    {
        foreach (var candidate in candidates)
        {
            if (FolderPath.AreSame(candidate.Folder, folder) && candidate.Environments.FirstOrDefault(accepts) is { } environment)
                return (candidate, environment);
        }
        return null;
    }

    public static string LeafName(string folder) =>
        Path.GetFileName(FolderPath.Normalize(folder)) is { Length: > 0 } leaf ? leaf : folder;

    /// <summary>Worktree de Claude Code, dossier de l'application pour une session sans dossier, ou dossier ordinaire (null).</summary>
    public static UnclassifiedKind? KindOf(string folder)
    {
        var path = FolderPath.Normalize(folder).Replace('/', '\\');
        if (path.Contains(@"\.claude\worktrees\", StringComparison.OrdinalIgnoreCase))
            return UnclassifiedKind.Worktree;
        if (path.Contains(@"\scratch-workspaces\", StringComparison.OrdinalIgnoreCase))
            return UnclassifiedKind.NoFolder;
        return null;
    }

    private static Group Subgroup(WorkspaceStore store, Group unclassified, UnclassifiedKind kind) =>
        store.UnclassifiedSubgroup(unclassified, kind,
            Localizer.Instance[kind == UnclassifiedKind.Worktree ? "Worktrees" : "Sessions without a folder"]);

    /// <summary>
    /// Range "Non classées" : un projet dont le dossier a depuis un projet classé y rejoint ce projet avec ses
    /// sessions, un worktree ou un dossier de session sans dossier rangé à la racine du groupe va dans son sous-groupe
    /// (le second prend le titre de sa première session s'il porte encore le nom du dossier). Vrai si quelque chose a changé.
    /// </summary>
    private bool Tidy()
    {
        if (_store.ExistingUnclassifiedGroup() is not { } unclassified)
            return false;
        var classified = _store.Workspace.AllProjects().Where(p => !_store.IsInUnclassified(p)).ToList();
        var changed = false;
        foreach (var project in _store.ProjectsInside(unclassified).Where(p => p.FreeSessionsGroup is null).ToList())
        {
            if (MatchingProject(classified, project.Folder, UsesDefaultConfig) is { } target)
            {
                _store.MergeProject(project, target.Project);
                changed = true;
                continue;
            }
            if (_store.Workspace.ParentGroupOf(project) != unclassified || KindOf(project.Folder) is not { } kind)
                continue;
            _store.Move(project, Subgroup(_store, unclassified, kind));
            if (kind == UnclassifiedKind.NoFolder && project.Name == LeafName(project.Folder)
                && _store.SessionsInside(project).MinBy(s => s.CreatedAt) is { } first)
                _store.Rename(project, first.Name);
            changed = true;
        }
        return changed;
    }

    private void Register(ClaudeAppScan scan)
    {
        var inApp = scan.Sessions.Select(s => s.CliSessionId).ToHashSet();
        var latest = scan.Sessions.OrderByDescending(s => s.LastActivityAt).FirstOrDefault();
        foreach (var session in _store.Sessions.ToList())
        {
            // Déjà liée : jamais réinscrite, même si elle a été supprimée dans l'application.
            if (session.NeverStarted || session.Provider != SessionProvider.Claude || session.AppSessionId is not null
                || inApp.Contains(session.ClaudeSessionId))
                continue;
            var environment = _store.Workspace.FindEnvironment(session.EnvironmentId, out var project);
            if (environment is null || project is null || !UsesDefaultConfig(environment))
                continue;
            var transcript = TranscriptLocator.Locate(_projectsRoot, project.Folder, session.ClaudeSessionId);
            if (!File.Exists(transcript))
                continue;
            var options = _store.LaunchOptionsOf(session);
            var tail = TranscriptTail.Read(transcript);
            var registration = new ClaudeAppRegistration(
                session.ClaudeSessionId,
                project.Folder,
                session.Name,
                session.CreatedAt,
                session.LastActiveAt,
                tail.Model ?? latest?.Model,
                options.Effort is { Length: > 0 } effort ? effort : latest?.Effort ?? "medium",
                options.PermissionMode == PermissionMode.Manual ? "default" : PermissionModes.CliName(options.PermissionMode),
                tail.BridgeSessionId);
            if (scan.Folder!.Register(registration) is { } appSessionId)
                _store.LinkAppSession(session, appSessionId);
        }
    }

    /// <summary>
    /// Rattache aux sessions de HAICtor inscrites dans l'application la dernière session Remote Control ouverte par
    /// Claude Code (option --remote-control) : sans ce lien, l'application la montre une seconde fois, dans son groupe
    /// "Remote Control". Une nouvelle session Remote Control est ouverte à chaque reprise, le lien suit la dernière.
    /// </summary>
    private void LinkBridgeSessions(ClaudeAppScan scan)
    {
        var linked = _store.Sessions.Select(s => s.AppSessionId).ToHashSet();
        foreach (var (appSessionId, bridgeSessionId) in scan.NewBridges)
            if (linked.Contains(appSessionId))
                scan.Folder!.LinkBridgeSession(appSessionId, bridgeSessionId);
    }

    private static bool UsesDefaultConfig(EnvironmentProfile environment) =>
        string.IsNullOrWhiteSpace(environment.Variables.GetValueOrDefault(TranscriptLocator.ConfigDirectoryVariable));
}
