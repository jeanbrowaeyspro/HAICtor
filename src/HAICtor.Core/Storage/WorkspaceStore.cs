using HAICtor.Core.Model;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Storage;

/// <summary>
/// Espace de travail (workspace.json) et sessions (sessions.json) : chargement, modifications et
/// enregistrement immédiat après chaque modification. Supprimer un élément supprime tout ce qu'il contient.
/// </summary>
public sealed class WorkspaceStore
{
    private readonly AppPaths _paths;
    private readonly SessionCatalog _catalog;

    public WorkspaceStore(AppPaths paths)
    {
        _paths = paths;
        Workspace = JsonFile.Load(paths.WorkspaceFile, () => new Workspace());
        _catalog = JsonFile.Load(paths.SessionsFile, () => new SessionCatalog());
        // Au démarrage, aucun processus ne tourne : toute session est terminée et reprenable.
        foreach (var session in Sessions)
            session.State = SessionState.Ended;
        foreach (var group in Workspace.AllGroups())
            SetFreeSessionsFolder(group);
        // Un projet a toujours au moins un environnement : celui créé avec lui, ou ajouté ici aux projets plus anciens.
        var withoutEnvironment = Workspace.AllProjects().Where(p => p.Environments.Count == 0).ToList();
        foreach (var project in withoutEnvironment)
            AddDefaultEnvironment(project);
        // Organisation reçue par une version qui ne ramenait pas les dossiers au profil de ce poste.
        var relocated = LocalizeFolders(Workspace);
        if (withoutEnvironment.Count > 0 || relocated)
            JsonFile.Save(paths.WorkspaceFile, Workspace);
        // Les versions antérieures écrivaient les choix par défaut dans chaque environnement, même sans choix fait :
        // ces environnements suivent désormais le réglage général.
        foreach (var environment in Workspace.AllProjects().SelectMany(p => p.Environments))
        {
            if (environment.LaunchOptions == new SessionOptions())
                environment.LaunchOptions = null;
        }
        // Les versions antérieures pouvaient ranger un groupe après "Non classées", toujours dernier désormais.
        if (Workspace.AllGroups().FirstOrDefault(IsUnclassified) is { } unclassified)
        {
            var siblings = Workspace.SiblingsOf(unclassified);
            siblings.Remove(unclassified);
            siblings.Add(unclassified);
        }
        // Les versions antérieures ne distinguaient pas le nom choisi du nom donné par HAICtor.
        if (_catalog.Version < SessionCatalog.CurrentVersion)
        {
            foreach (var session in Sessions)
                session.NameChosen = !SessionNames.IsAutomatic(session.Name);
            _catalog.Version = SessionCatalog.CurrentVersion;
            SaveSessions();
        }
    }

    /// <summary>Session renommée (par l'utilisateur ou par le titre de Claude), après enregistrement.</summary>
    public event EventHandler<SessionRename>? SessionRenamed;

    /// <summary>Réglage général des nouvelles sessions (paramètres de HAICtor), relu à chaque lancement.</summary>
    public Func<SessionOptions> DefaultLaunchOptions { get; set; } = () => new SessionOptions();

    /// <summary>Environnement créé avec le projet : local, dans le dossier du projet, du même nom que lui.</summary>
    private static EnvironmentProfile AddDefaultEnvironment(Project project)
    {
        var environment = new EnvironmentProfile { Name = project.Name };
        project.Environments.Add(environment);
        return environment;
    }

    /// <summary>Emplacements des fichiers de HAICtor (relais des sessions, réglages passés à Claude Code).</summary>
    public AppPaths Paths => _paths;

    public Workspace Workspace { get; }

    public List<Session> Sessions => _catalog.Sessions;

    /// <summary>Sessions de l'application Claude supprimées dans HAICtor, à ne plus reprendre.</summary>
    public IReadOnlyCollection<string> IgnoredAppSessions => _catalog.IgnoredAppSessions;

    /// <summary>Fils de Codex dont la session a été supprimée dans HAICtor, à ne plus reprendre.</summary>
    public IReadOnlyCollection<string> IgnoredCodexThreads => _catalog.IgnoredCodexThreads;

    public void Save()
    {
        JsonFile.Save(_paths.WorkspaceFile, Workspace);
        SaveSessions();
    }

    /// <summary>Organisation reçue d'un autre poste et appliquée (l'arbre doit être reconstruit).</summary>
    public event EventHandler? WorkspaceImported;

    /// <summary>
    /// Texte de workspace.json pour la synchronisation (fin de ligne LF), dossiers des projets sous le profil écrits
    /// avec %USERPROFILE% (<see cref="ProfilePaths"/>).
    /// </summary>
    public byte[] ExportWorkspace()
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<Workspace>(
            System.Text.Json.JsonSerializer.Serialize(Workspace, JsonFile.Options), JsonFile.Options)!;
        foreach (var project in copy.AllProjects())
            project.Folder = ProfilePaths.Neutral(project.Folder, _paths.UserProfile);
        return JsonFile.SyncBytes(copy);
    }

    /// <summary>Dossiers des projets ramenés au profil de ce poste (<see cref="ProfilePaths.Local"/>). Rend vrai si l'un a changé.</summary>
    private bool LocalizeFolders(Workspace workspace)
    {
        var changed = false;
        foreach (var project in workspace.AllProjects())
        {
            var folder = ProfilePaths.Local(project.Folder, _paths.UserProfile, Directory.Exists);
            changed |= folder != project.Folder;
            project.Folder = folder;
        }
        return changed;
    }

    /// <summary>
    /// Remplace les groupes et projets par ceux reçus d'un autre poste. Un projet ou groupe local qui porte des sessions
    /// et manque dans le texte reçu est gardé à la racine, pour qu'aucune session ne perde son projet. Rend faux si le
    /// texte est illisible.
    /// </summary>
    public bool ImportWorkspace(byte[] json)
    {
        if (JsonFile.TryDeserialize<Workspace>(json) is not { } received)
            return false;
        LocalizeFolders(received);
        var orphans = Sessions.Select(s => s.ProjectId).Distinct()
            .Where(id => received.FindProject(id) is null)
            .Select(id => Workspace.FindProject(id))
            .OfType<Project>()
            .ToList();
        foreach (var project in orphans)
        {
            if (project.FreeSessionsGroup is { } group)
                received.Groups.Add(new Group { Id = group.Id, Name = group.Name });
            else
                received.Projects.Add(project);
        }
        Workspace.Groups = received.Groups;
        Workspace.Projects = received.Projects;
        foreach (var group in Workspace.AllGroups())
            SetFreeSessionsFolder(group);
        foreach (var project in Workspace.AllProjects().Where(p => p.Environments.Count == 0))
            AddDefaultEnvironment(project);
        JsonFile.Save(_paths.WorkspaceFile, Workspace);
        WorkspaceImported?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Enregistre seulement les sessions (changement d'état fréquent).</summary>
    public void SaveSessions() => JsonFile.Save(_paths.SessionsFile, _catalog);

    public Group AddGroup(Group? parent, string name)
    {
        var group = NewGroup(name);
        Insert(parent?.Groups ?? Workspace.Groups, group, null);
        Save();
        return group;
    }

    private Group NewGroup(string name)
    {
        var group = new Group { Name = name };
        SetFreeSessionsFolder(group);
        return group;
    }

    /// <summary>Dossier des sessions libres du groupe, dans les données locales de HAICtor, créé au premier besoin.</summary>
    private void SetFreeSessionsFolder(Group group) =>
        group.FreeSessions.Folder = _paths.GroupSessionsDirectory(group.Id);

    /// <summary>Dossier des sessions libres du groupe, créé s'il n'existe pas encore.</summary>
    public string FreeSessionsFolder(Group group) => Directory.CreateDirectory(group.FreeSessions.Folder).FullName;

    /// <summary>CLAUDE.md du dossier des sessions libres du groupe, créé vide s'il n'existe pas encore.</summary>
    public string GroupClaudeFile(Group group)
    {
        var file = Path.Combine(FreeSessionsFolder(group), "CLAUDE.md");
        if (!File.Exists(file))
            File.WriteAllText(file, "");
        return file;
    }

    /// <summary>Premier projet (sessions libres comprises) du dossier, casse ignorée, qui a un environnement ; null sinon.</summary>
    public Project? ProjectOfFolder(string folder) =>
        Workspace.SessionProjects().FirstOrDefault(p => p.Environments.Count > 0 && FolderPath.AreSame(p.Folder, folder));

    /// <summary>Crée le projet avec son environnement (<see cref="AddDefaultEnvironment"/>).</summary>
    public Project AddProject(Group? parent, string name, string folder)
    {
        var project = new Project { Name = name, Folder = folder };
        AddDefaultEnvironment(project);
        (parent?.Projects ?? Workspace.Projects).Add(project);
        Save();
        return project;
    }

    public EnvironmentProfile AddEnvironment(Project project, string name, Dictionary<string, string> variables)
    {
        var environment = new EnvironmentProfile { Name = name, Variables = variables };
        project.Environments.Add(environment);
        Save();
        return environment;
    }

    public void UpdateEnvironment(EnvironmentProfile environment, string name, Dictionary<string, string> variables)
    {
        environment.Name = name;
        environment.Variables = variables;
        Save();
    }

    /// <param name="nameChosen">Nom choisi par l'utilisateur (<see cref="Session.NameChosen"/>), faux pour un nom donné par HAICtor.</param>
    /// <param name="provider">Agent qui mène la session, fixé une fois pour toutes.</param>
    public Session AddSession(Project project, EnvironmentProfile environment, string name, bool nameChosen = true,
        SessionProvider provider = SessionProvider.Claude)
    {
        var session = new Session
        {
            Name = name, NameChosen = nameChosen, ProjectId = project.Id, EnvironmentId = environment.Id, Provider = provider,
        };
        Sessions.Add(session);
        Save();
        return session;
    }

    /// <summary>
    /// Reprend une session de l'application Claude : déjà lancée, elle s'ouvre par --resume. Archivée dans
    /// l'application, elle arrive dans les sessions archivées.
    /// </summary>
    public Session ImportAppSession(Project project, EnvironmentProfile environment, string name, Guid claudeSessionId,
        string appSessionId, DateTime createdAt, DateTime lastActiveAt, bool archived = false)
    {
        var session = new Session
        {
            Name = name,
            ProjectId = project.Id,
            EnvironmentId = environment.Id,
            ClaudeSessionId = claudeSessionId,
            AppSessionId = appSessionId,
            CreatedAt = createdAt,
            LastActiveAt = lastActiveAt,
            NeverStarted = false,
            IsArchived = archived,
        };
        Sessions.Add(session);
        SaveSessions();
        return session;
    }

    /// <summary>Reprend un fil de Codex créé hors de HAICtor ; archivé dans Codex, il arrive dans les sessions archivées.</summary>
    public Session ImportCodexThread(Project project, EnvironmentProfile environment, Providers.Codex.CodexThread thread, bool archived)
    {
        var session = new Session
        {
            Name = thread.Name.Length > 0 ? thread.Name : project.Name,
            ProjectId = project.Id,
            EnvironmentId = environment.Id,
            Provider = SessionProvider.Codex,
            CodexThreadId = thread.Id,
            CreatedAt = thread.CreatedAt.LocalDateTime,
            LastActiveAt = thread.UpdatedAt.LocalDateTime,
            NeverStarted = false,
            IsArchived = archived,
            // Modèle laissé à Codex, qui garde celui du fil.
            LaunchOptions = DefaultLaunchOptions() with { Model = "", Effort = "" },
        };
        Sessions.Add(session);
        SaveSessions();
        return session;
    }

    /// <summary>
    /// Copie de <paramref name="source"/> qui reprend la copie <paramref name="copyId"/> de sa conversation (.jsonl de Claude
    /// Code ou fil de l'agent), rangée juste sous elle, avec ses options de lancement.
    /// </summary>
    public Session DuplicateSession(Session source, string copyId, string name)
    {
        var session = new Session
        {
            Name = name,
            NameChosen = true,
            ProjectId = source.ProjectId,
            EnvironmentId = source.EnvironmentId,
            Provider = source.Provider,
            NeverStarted = false,
            RemoteControl = source.RemoteControl,
            LaunchOptions = source.LaunchOptions,
        };
        if (source.Provider == SessionProvider.Claude)
            session.ClaudeSessionId = Guid.Parse(copyId);
        else
            session.AgentSessionId = copyId;
        Sessions.Insert(Sessions.IndexOf(source) + 1, session);
        SaveSessions();
        return session;
    }

    /// <summary>Mémorise la session de l'application Claude qui correspond à la session de HAICtor.</summary>
    public void LinkAppSession(Session session, string appSessionId)
    {
        session.AppSessionId = appSessionId;
        SaveSessions();
    }

    /// <summary>
    /// Groupe des sessions de l'application Claude sans projet du même dossier, créé à la racine la première fois
    /// ou s'il a été supprimé. Renommé par l'utilisateur, il reste le même. Il ne se déplace pas et reste toujours le
    /// dernier de son groupe parent (<see cref="IsUnclassified"/>).
    /// </summary>
    public Group UnclassifiedGroup(string name)
    {
        if (ExistingUnclassifiedGroup() is { } existing)
            return existing;
        var group = NewGroup(name);
        Workspace.Groups.Add(group);
        _catalog.UnclassifiedGroupId = group.Id;
        Save();
        return group;
    }

    /// <summary>Groupe "Non classées" s'il existe, sans le créer.</summary>
    public Group? ExistingUnclassifiedGroup() => FindGroup(_catalog.UnclassifiedGroupId);

    /// <summary>
    /// Sous-groupe de "Non classées" pour une sorte de dossier, créé en fin de ses sous-groupes la première fois ou
    /// s'il a été supprimé. Renommé ou déplacé par l'utilisateur, il reste le même.
    /// </summary>
    public Group UnclassifiedSubgroup(Group unclassified, UnclassifiedKind kind, string name)
    {
        if (FindGroup(_catalog.UnclassifiedSubgroupIds.GetValueOrDefault(kind)) is { } existing)
            return existing;
        var group = NewGroup(name);
        unclassified.Groups.Add(group);
        _catalog.UnclassifiedSubgroupIds[kind] = group.Id;
        Save();
        return group;
    }

    private Group? FindGroup(Guid? id) => id is null ? null : Workspace.AllGroups().FirstOrDefault(g => g.Id == id);

    /// <summary>Vrai si le groupe ou le projet est rangé dans "Non classées", à n'importe quelle profondeur.</summary>
    public bool IsInUnclassified(WorkspaceItem item) =>
        Workspace.ParentGroupOf(item) is { } parent && ExistingUnclassifiedGroup() is { } unclassified
        && (parent == unclassified || Workspace.IsInside(parent, unclassified));

    /// <summary>
    /// Rattache toutes les sessions du projet à un autre projet du même dossier (même environnement s'il a les mêmes
    /// variables, sinon le premier), puis retire le projet vidé. Les historiques restent en place : même dossier.
    /// </summary>
    public void MergeProject(Project source, Project target)
    {
        foreach (var session in SessionsInside(source))
        {
            var variables = Workspace.FindEnvironment(session.EnvironmentId, out _)?.Variables ?? [];
            var environment = target.Environments.FirstOrDefault(e => SameVariables(e.Variables, variables)) ?? target.Environments[0];
            session.ProjectId = target.Id;
            session.EnvironmentId = environment.Id;
        }
        Workspace.SiblingsOf(source).Remove(source);
        Save();
    }

    private static bool SameVariables(Dictionary<string, string> first, Dictionary<string, string> second) =>
        first.Count == second.Count && first.All(pair => second.TryGetValue(pair.Key, out var value) && value == pair.Value);

    /// <summary>
    /// Renomme l'élément. L'environnement unique d'un projet qui porte son nom suit le nouveau nom, comme le projet
    /// caché des sessions libres d'un groupe. Le nom d'une session est alors choisi : le titre de Claude ne le
    /// remplace plus.
    /// </summary>
    public void Rename(WorkspaceItem item, string name)
    {
        if (item is Session session)
        {
            SetName(session, name, chosen: true);
            return;
        }
        if (item is Group group)
            group.FreeSessions.Name = group.FreeSessions.Environments[0].Name = name;
        if (item is Project { Environments: [var single] } && single.Name == item.Name)
            single.Name = name;
        item.Name = name;
        Save();
    }

    /// <summary>
    /// Donne à la session le titre de Claude (<see cref="SessionNames.WithTitle"/>), sauf si l'utilisateur lui a
    /// choisi un nom. Vrai si le nom a changé.
    /// </summary>
    public bool ApplyTitle(Session session, string? title)
    {
        if (session.NameChosen || title is null)
            return false;
        var name = SessionNames.WithTitle(session.Name, title);
        if (name == session.Name)
            return false;
        SetName(session, name, chosen: false);
        return true;
    }

    private void SetName(Session session, string name, bool chosen)
    {
        var oldName = session.Name;
        session.Name = name;
        session.NameChosen |= chosen;
        SaveSessions();
        SessionRenamed?.Invoke(this, new SessionRename(session, oldName, chosen));
    }

    public void SetState(Session session, SessionState state)
    {
        // Appelé à chaque activité de la session : le fichier n'est réécrit que si l'état (ou NeverStarted) change, la date
        // de dernière activité est seulement mise à jour en mémoire et partira avec la prochaine écriture.
        var changed = session.State != state || (state != SessionState.Ended && session.NeverStarted);
        session.State = state;
        session.LastActiveAt = DateTime.Now;
        if (state != SessionState.Ended)
            session.NeverStarted = false;
        if (changed)
            SaveSessions();
    }

    public void SetUnread(Session session, bool unread)
    {
        session.Unread = unread;
        SaveSessions();
    }

    public void SetRemoteControl(Session session, bool enabled)
    {
        session.RemoteControl = enabled;
        SaveSessions();
    }

    /// <summary>
    /// Nouvel identifiant de Claude Code (après un /clear) : sa reprise et son historique suivent le nouveau fichier
    /// .jsonl, sans les conversations d'avant les compactages (le chat repart vide).
    /// </summary>
    public void SetClaudeSessionId(Session session, Guid claudeSessionId)
    {
        session.ClaudeSessionId = claudeSessionId;
        session.EarlierClaudeSessionIds.Clear();
        SaveSessions();
    }

    public void SetSummary(Session session, TurnSummary summary)
    {
        session.Summary = summary;
        SaveSessions();
    }

    /// <summary>
    /// Choix fait pendant la session : mémorisé pour elle et, comme dernier choix, dans son environnement. Les sessions
    /// libres d'un groupe partent toujours du réglage général : leur environnement caché ne garde aucun choix.
    /// </summary>
    public void SetLaunchOptions(Session session, SessionOptions options)
    {
        SetSessionOptions(session, options);
        var environment = Workspace.FindEnvironment(session.EnvironmentId, out var project);
        if (environment is null || project?.FreeSessionsGroup is not null || environment.LaunchOptions == options)
            return;
        environment.LaunchOptions = options;
        JsonFile.Save(_paths.WorkspaceFile, Workspace);
    }

    /// <summary>Choix avec lesquels la session a été lancée : mémorisés pour sa reprise, sans toucher à l'environnement.</summary>
    public void SetSessionOptions(Session session, SessionOptions options)
    {
        if (session.LaunchOptions == options)
            return;
        session.LaunchOptions = options;
        SaveSessions();
    }

    /// <summary>
    /// Choix de lancement de la session : les siens s'ils sont connus, sinon le dernier choix de son environnement,
    /// sinon le réglage général des nouvelles sessions. Session Claude : sans modèle ni effort inconnus de Claude Code.
    /// </summary>
    public SessionOptions LaunchOptionsOf(Session session) => ForProvider(session, ChosenOptionsOf(session));

    /// <summary>
    /// Choix de la session tels que retenus, quel que soit son agent : les siens, sinon ceux de son environnement, sinon
    /// le réglage général. Son modèle donne le fournisseur d'une nouvelle session (<see cref="ProviderOfNewSession"/>).
    /// </summary>
    public SessionOptions ChosenOptionsOf(Session session)
    {
        if (session.LaunchOptions is { } own)
            return own;
        var environment = Workspace.FindEnvironment(session.EnvironmentId, out _);
        var options = environment?.LaunchOptions ?? DefaultLaunchOptions();
        return session.NeverStarted ? ForUsableAgent(options, environment) : options;
    }

    /// <summary>
    /// Agent d'une session jamais lancée : celui du modèle choisi pour elle, sinon celui du modèle par défaut, ou un autre
    /// si celui-ci n'est pas utilisable (<see cref="AgentAvailability"/>).
    /// </summary>
    public SessionProvider ProviderOfNewSession(Session session)
    {
        var model = ChosenOptionsOf(session).Model;
        var provider = ModelCatalog.ProviderOf(model);
        if (session.LaunchOptions is not null && model.Length > 0 && ModelCatalog.Models.Any(choice => choice.Value == model))
            return provider;
        return AgentAvailability.ReplacementFor(provider, Workspace.FindEnvironment(session.EnvironmentId, out _)?.Variables) ?? provider;
    }

    /// <summary>Choix d'une nouvelle session de l'environnement, sans le modèle d'un agent inutilisable.</summary>
    public SessionOptions NewSessionOptionsOf(EnvironmentProfile environment) => ForUsableAgent(LaunchOptionsOf(environment), environment);

    /// <summary>Modèle d'un agent inutilisable : modèle et effort laissés à l'agent qui le remplace.</summary>
    private static SessionOptions ForUsableAgent(SessionOptions options, EnvironmentProfile? environment) =>
        AgentAvailability.ReplacementFor(ModelCatalog.ProviderOf(options.Model), environment?.Variables) is null
            ? options
            : options with { Model = "", Effort = "" };

    /// <summary>Fournisseur de la session changé (nouvelle session, bascule vers l'autre agent).</summary>
    public void SetProvider(Session session, SessionProvider provider)
    {
        if (session.Provider == provider)
            return;
        session.Provider = provider;
        SaveSessions();
    }

    private static SessionOptions ForProvider(Session session, SessionOptions options) =>
        session.Provider == SessionProvider.Claude ? SessionCommands.ForClaude(options) : options;

    /// <summary>Choix d'une nouvelle session de l'environnement : son dernier choix, sinon le réglage général.</summary>
    public SessionOptions LaunchOptionsOf(EnvironmentProfile environment) => environment.LaunchOptions ?? DefaultLaunchOptions();

    /// <summary>Range la session dans les sessions archivées, ou la remet à sa place dans l'arbre.</summary>
    public void SetArchived(Session session, bool archived)
    {
        if (session.IsArchived == archived)
            return;
        session.IsArchived = archived;
        SaveSessions();
        SessionArchivedChanged?.Invoke(this, session);
    }

    /// <summary>Session archivée ou restaurée, après enregistrement (application Claude à suivre).</summary>
    public event EventHandler<Session>? SessionArchivedChanged;

    /// <summary>Sessions de l'environnement affichées dans l'arbre (sans les archivées).</summary>
    public IEnumerable<Session> SessionsOf(EnvironmentProfile environment) =>
        Sessions.Where(s => s.EnvironmentId == environment.Id && !s.IsArchived);

    /// <summary>Sessions archivées, la plus récemment active en premier, avec leur projet et leur environnement.</summary>
    public IEnumerable<(Session Session, Project Project, EnvironmentProfile Environment)> ArchivedSessions()
    {
        foreach (var session in Sessions.Where(s => s.IsArchived).OrderByDescending(s => s.LastActiveAt))
        {
            if (Workspace.FindEnvironment(session.EnvironmentId, out var project) is { } environment)
                yield return (session, project!, environment);
        }
    }

    /// <summary>Sessions supprimées en même temps que l'élément (pour la demande de confirmation), archivées comprises.</summary>
    public IReadOnlyList<Session> SessionsInside(WorkspaceItem item)
    {
        var environments = EnvironmentsInside(item).Select(e => e.Id).ToHashSet();
        return item is Session session
            ? [session]
            : Sessions.Where(s => environments.Contains(s.EnvironmentId)).ToList();
    }

    /// <summary>Sessions de l'élément affichées dans l'arbre (sans les archivées).</summary>
    public IReadOnlyList<Session> SessionsShownInside(WorkspaceItem item) =>
        SessionsInside(item).Where(s => !s.IsArchived).ToList();

    /// <summary>
    /// Projets supprimés en même temps que l'élément : le projet lui-même, ou ceux d'un groupe et de ses sous-groupes,
    /// projets cachés de leurs sessions libres compris.
    /// </summary>
    public IReadOnlyList<Project> ProjectsInside(WorkspaceItem item) => item switch
    {
        Group group => Workspace.AllGroups()
            .Where(g => Workspace.IsInside(g, group))
            .Prepend(group)
            .SelectMany(g => g.Projects.Prepend(g.FreeSessions))
            .ToList(),
        Project project => [project],
        _ => [],
    };

    public void Delete(WorkspaceItem item)
    {
        var removedSessions = SessionsInside(item).ToHashSet();
        RemoveSessions(removedSessions);
        switch (item)
        {
            case Group group:
                Workspace.SiblingsOf(group).Remove(group);
                break;
            case Project project:
                Workspace.SiblingsOf(project).Remove(project);
                break;
            case EnvironmentProfile environment:
                Workspace.FindEnvironment(environment.Id, out var owner);
                owner?.Environments.Remove(environment);
                break;
        }
        Save();
        DeleteRelayFolders(removedSessions);
        SessionsDeleted?.Invoke(this, removedSessions);
    }

    /// <summary>Sessions supprimées par l'utilisateur, après enregistrement (agent à prévenir).</summary>
    public event EventHandler<IReadOnlyCollection<Session>>? SessionsDeleted;

    /// <summary>
    /// Retire les sessions déjà lancées dont Claude Code a supprimé le fichier .jsonl (conversations de plus de
    /// 30 jours effacées à son démarrage, session fermée sans aucun message) : il n'y a plus rien à reprendre. Une
    /// session dont le dossier projects est introuvable (disque absent) est gardée. À appeler au démarrage, avant
    /// tout lancement. Une session Mistral archivée sans copie de son fil (supprimée avec les sessions archivées) est
    /// retirée de même. Renvoie le nombre de sessions retirées.
    /// </summary>
    /// <param name="projectsRootOf">Dossier projects de Claude Code selon les variables de l'environnement.</param>
    public int RemoveSessionsWithoutTranscript(Func<IReadOnlyDictionary<string, string>, string> projectsRootOf)
    {
        var threads = new AgentThreads(_paths.VibeThreadsDirectory);
        var lost = Sessions
            .Where(s => !s.NeverStarted && s.Provider == SessionProvider.Mistral && s.IsArchived && !threads.Exists(s.VibeSessionId))
            .ToHashSet();
        foreach (var session in Sessions.Where(s => !s.NeverStarted && s.Provider == SessionProvider.Claude))
        {
            if (Workspace.FindEnvironment(session.EnvironmentId, out var project) is not { } environment)
                continue;
            var projectsRoot = projectsRootOf(environment.Variables);
            if (Directory.Exists(projectsRoot)
                && !File.Exists(TranscriptLocator.Locate(projectsRoot, WorkingFolderOf(session, project!), session.ClaudeSessionId)))
                lost.Add(session);
        }
        if (lost.Count == 0)
            return 0;
        RemoveSessions(lost);
        SaveSessions();
        DeleteRelayFolders(lost);
        return lost.Count;
    }

    private void RemoveSessions(HashSet<Session> removed)
    {
        Sessions.RemoveAll(removed.Contains);
        // Une session de l'application Claude supprimée ici n'est pas reprise à la lecture suivante.
        _catalog.IgnoredAppSessions.AddRange(removed
            .Select(s => s.AppSessionId)
            .OfType<string>()
            .Where(id => !_catalog.IgnoredAppSessions.Contains(id)));
        _catalog.IgnoredCodexThreads.AddRange(removed.SelectMany(s => s.CodexThreads()).Except(_catalog.IgnoredCodexThreads));
    }

    /// <summary>Sessions arrêtées avant leur suppression : leur relais n'a plus lieu d'être.</summary>
    private void DeleteRelayFolders(IEnumerable<Session> removed)
    {
        foreach (var session in removed)
            RelayCleaner.DeleteSessionFolder(_paths.RelayDirectory, session.Id);
    }

    /// <summary>
    /// Nettoyage du relais au démarrage : dossiers des sessions inconnues supprimés, events.jsonl trop gros raccourcis.
    /// </summary>
    /// <param name="isRunning">Vrai pour une session en cours, dont le dossier n'est jamais touché.</param>
    public RelayCleanup CleanUpRelay(Func<Guid, bool> isRunning) =>
        RelayCleaner.CleanUp(_paths.RelayDirectory, Sessions.Select(s => s.Id), isRunning);

    /// <summary>Vrai pour le groupe "Non classées" (<see cref="UnclassifiedGroup"/>).</summary>
    public bool IsUnclassified(Group group) => group.Id == _catalog.UnclassifiedGroupId;

    /// <summary>
    /// Vrai si le groupe ou le projet peut être rangé dans le parent (null : racine), sans boucle et jamais "Non classées".
    /// Sans <paramref name="index"/>, en fin de liste d'un autre parent. Avec, à cette place parmi les éléments de même
    /// type du parent (comptée sans l'élément lui-même), si sa place change.
    /// </summary>
    public bool CanMove(WorkspaceItem item, Group? parent, int? index = null) => item switch
    {
        Group group => !IsUnclassified(group)
            && parent != group
            && (parent is null || !Workspace.IsInside(parent, group))
            && Changes(Workspace.SiblingsOf(group), parent?.Groups ?? Workspace.Groups, group, index),
        Project project => Changes(Workspace.SiblingsOf(project), parent?.Projects ?? Workspace.Projects, project, index),
        _ => false,
    };

    /// <summary>Range un groupe ou un projet dans un groupe ou à la racine (parent null), en fin de liste ou à la place donnée.</summary>
    public void Move(WorkspaceItem item, Group? parent, int? index = null)
    {
        if (!CanMove(item, parent, index))
            throw new InvalidOperationException($"Déplacement impossible de \"{item.Name}\".");
        switch (item)
        {
            case Group group:
                Workspace.SiblingsOf(group).Remove(group);
                Insert(parent?.Groups ?? Workspace.Groups, group, index);
                break;
            case Project project:
                Workspace.SiblingsOf(project).Remove(project);
                Insert(parent?.Projects ?? Workspace.Projects, project, index);
                break;
        }
        Save();
    }

    /// <summary>Place de l'élément parmi les éléments de même type de son parent.</summary>
    private int IndexOf(WorkspaceItem item) => item switch
    {
        Group group => Workspace.SiblingsOf(group).IndexOf(group),
        Project project => Workspace.SiblingsOf(project).IndexOf(project),
        _ => -1,
    };

    /// <summary>Vrai si l'élément peut monter (delta -1) ou descendre (delta +1) d'une place parmi ses frères.</summary>
    public bool CanShift(WorkspaceItem item, int delta) => CanMove(item, Workspace.ParentGroupOf(item), IndexOf(item) + delta);

    public void Shift(WorkspaceItem item, int delta) => Move(item, Workspace.ParentGroupOf(item), IndexOf(item) + delta);

    /// <summary>
    /// Place, parmi les éléments de même type du parent de <paramref name="target"/>, d'un élément déposé juste avant ou
    /// juste après lui. Les groupes s'affichant avant les projets, un groupe déposé contre un projet va en fin des
    /// groupes, un projet déposé contre un groupe en tête des projets (en fin contre "Non classées", affiché après eux).
    /// </summary>
    public int IndexNear(WorkspaceItem item, WorkspaceItem target, bool after) => (item, target) switch
    {
        (Group group, Group near) => IndexNear(Workspace.SiblingsOf(near), group, near, after),
        (Project project, Project near) => IndexNear(Workspace.SiblingsOf(near), project, near, after),
        (Group, _) => int.MaxValue,
        (_, Group near) when IsUnclassified(near) => int.MaxValue,
        _ => 0,
    };

    private static int IndexNear<T>(List<T> siblings, T item, T near, bool after)
    {
        var index = siblings.IndexOf(near) + (after ? 1 : 0);
        var current = siblings.IndexOf(item);
        return current >= 0 && current < index ? index - 1 : index;
    }

    /// <summary>Place finale dans la liste (comptée sans l'élément), bornée pour laisser "Non classées" en dernier.</summary>
    private int PlaceIn<T>(List<T> list, T item, int? index) where T : WorkspaceItem
    {
        var others = list.Where(o => o != item).ToList();
        var last = others.Count - (others.Any(o => o is Group g && IsUnclassified(g)) ? 1 : 0);
        return Math.Clamp(index ?? last, 0, last);
    }

    private void Insert<T>(List<T> list, T item, int? index) where T : WorkspaceItem =>
        list.Insert(PlaceIn(list, item, index), item);

    /// <summary>Vrai si l'élément change de parent, ou de place quand une place est demandée.</summary>
    private bool Changes<T>(List<T> current, List<T> target, T item, int? index) where T : WorkspaceItem =>
        current != target || index is not null && PlaceIn(target, item, index) != current.IndexOf(item);

    /// <summary>Rattache la session à un autre projet et à un autre environnement ; son historique y est déjà.</summary>
    public void MoveSession(Session session, Project project, EnvironmentProfile environment)
    {
        session.ProjectId = project.Id;
        session.EnvironmentId = environment.Id;
        session.PendingMoveFrom = null;
        SaveSessions();
        SessionMoved?.Invoke(this, session);
    }

    /// <summary>Session rattachée à un nouveau dossier de travail, son historique y étant déjà (application Claude à suivre).</summary>
    public event EventHandler<Session>? SessionMoved;

    /// <summary>
    /// Rattache le projet à un autre dossier : les nouvelles sessions s'y lancent aussitôt. Chaque session déjà lancée
    /// garde son ancien dossier (<see cref="Session.PendingMoveFrom"/>) jusqu'au déplacement de son historique.
    /// </summary>
    public void ChangeFolder(Project project, string folder)
    {
        foreach (var session in SessionsInside(project))
            MarkMoved(session, project.Folder, folder);
        project.Folder = folder;
        Save();
    }

    /// <summary>Un environnement peut changer de projet : celui d'un vrai projet qui en a d'autres.</summary>
    public bool CanMoveEnvironment(EnvironmentProfile environment) =>
        Workspace.FindEnvironment(environment.Id, out var owner) is not null
        && owner is { FreeSessionsGroup: null, Environments.Count: > 1 };

    /// <summary>Projets qui peuvent recevoir l'environnement : tous les vrais projets sauf le sien.</summary>
    public IReadOnlyList<Project> EnvironmentTargets(EnvironmentProfile environment)
    {
        Workspace.FindEnvironment(environment.Id, out var owner);
        return Workspace.AllProjects().Where(p => p != owner).ToList();
    }

    /// <summary>
    /// Range l'environnement en fin de liste d'un autre projet, avec ses variables, ses réglages de lancement et toutes
    /// ses sessions (archivées comprises). Sur un autre dossier, chaque session déjà lancée garde son ancien dossier
    /// jusqu'au déplacement de son historique.
    /// </summary>
    public void MoveEnvironment(EnvironmentProfile environment, Project target)
    {
        if (!CanMoveEnvironment(environment) || Workspace.FindEnvironment(environment.Id, out var source) is null
            || source == target || target.FreeSessionsGroup is not null)
            throw new InvalidOperationException($"Déplacement impossible de \"{environment.Name}\".");
        source!.Environments.Remove(environment);
        target.Environments.Add(environment);
        foreach (var session in Sessions.Where(s => s.EnvironmentId == environment.Id))
        {
            session.ProjectId = target.Id;
            MarkMoved(session, source.Folder, target.Folder);
        }
        Save();
    }

    /// <summary>
    /// Dossier de travail changé sous une session : son historique est encore dans l'ancien, sauf si elle n'a jamais
    /// été lancée ou si elle revient au dossier où il se trouve.
    /// </summary>
    private static void MarkMoved(Session session, string oldFolder, string newFolder)
    {
        if (session.NeverStarted)
            return;
        session.PendingMoveFrom ??= FolderPath.AreSame(oldFolder, newFolder) ? null : oldFolder;
        if (session.PendingMoveFrom is { } from && FolderPath.AreSame(from, newFolder))
            session.PendingMoveFrom = null;
    }

    /// <summary>Historique de la session arrivé dans le dossier de son projet : le déplacement en attente est fait.</summary>
    public void CompleteMove(Session session)
    {
        if (session.PendingMoveFrom is null)
            return;
        session.PendingMoveFrom = null;
        SaveSessions();
        SessionMoved?.Invoke(this, session);
    }

    /// <summary>Sessions dont l'historique attend de suivre le nouveau dossier de leur projet.</summary>
    public IReadOnlyList<Session> PendingMoves() => Sessions.Where(s => s.PendingMoveFrom is not null).ToList();

    /// <summary>Dossier de travail de la session : l'ancien tant que son déplacement est en attente, sinon celui du projet.</summary>
    public static string WorkingFolderOf(Session session, Project project) => session.PendingMoveFrom ?? project.Folder;

    /// <summary>
    /// Réglages de lancement des prochaines sessions de l'environnement ; null : le réglage général des nouvelles
    /// sessions (Paramètres).
    /// </summary>
    public void SetEnvironmentOptions(EnvironmentProfile environment, SessionOptions? options)
    {
        if (environment.LaunchOptions == options)
            return;
        environment.LaunchOptions = options;
        JsonFile.Save(_paths.WorkspaceFile, Workspace);
    }

    /// <summary>Données de lancement de Claude Code : nouvelle session, ou reprise si elle a déjà tourné.</summary>
    public SessionLaunchInfo GetLaunchInfo(Session session)
    {
        var environment = Workspace.FindEnvironment(session.EnvironmentId, out var project)
            ?? throw new InvalidOperationException($"Environnement introuvable pour la session {session.Id}.");
        if (project!.FreeSessionsGroup is { } group)
            FreeSessionsFolder(group);
        return new SessionLaunchInfo(
            session.Id,
            WorkingFolderOf(session, project!),
            environment.Variables,
            session.ClaudeSessionId,
            Resume: !session.NeverStarted,
            session.RemoteControl,
            LaunchOptionsOf(session));
    }

    private IEnumerable<EnvironmentProfile> EnvironmentsInside(WorkspaceItem item) => item is EnvironmentProfile environment
        ? [environment]
        : ProjectsInside(item).SelectMany(p => p.Environments);
}
