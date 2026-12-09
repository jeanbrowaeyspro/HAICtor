using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;

namespace HAICtor.Core.ViewModels;

/// <summary>Déplacement d'une session vers un autre projet et un autre environnement, confirmé par l'utilisateur.</summary>
public sealed record SessionMove(Session Session, Project Project, EnvironmentProfile Environment);

/// <summary>Projet rattaché à un autre dossier, confirmé par l'utilisateur.</summary>
public sealed record FolderChange(Project Project, string Folder);

/// <summary>Environnement rangé dans un autre projet avec ses sessions, confirmé par l'utilisateur.</summary>
public sealed record EnvironmentMove(EnvironmentProfile Environment, Project Target);

/// <summary>
/// Barre latérale : arbre groupes (et leurs sessions libres) > projets > environnements (affichés à partir de deux par
/// projet) > sessions et ses commandes
/// (créer, renommer, archiver, supprimer, ranger par glisser-déposer), recherche et filtres, rubrique des sessions
/// archivées. Lancement, arrêt et déplacement des sessions : demandés par événements, traités par la zone centrale.
/// </summary>
public sealed class SidebarViewModel : ObservableObject, IDisposable
{
    private readonly WorkspaceStore _store;
    private readonly AppSettings _settings;
    private readonly IDialogs _dialogs;
    private readonly IRecycleBin? _recycleBin;
    private readonly FolderDeletion _folderDeletion;
    private readonly SidebarMoves _moves;
    private readonly Localizer _text = Localizer.Instance;
    private readonly SessionResources _resources;
    private TreeNode? _selectedNode;
    private ItemDetails? _details;
    private bool _hasNoMatch;
    private bool _hasWaitingSession;
    private bool _isArchiveExpanded;
    private bool _isDashboardSelected;
    private readonly HashSet<Guid> _marked = [];
    private Guid? _markAnchor;
    private Guid? _markEnd;

    /// <param name="recycleBin">Corbeille où envoyer les dossiers des projets supprimés ; null : la question n'est jamais posée.</param>
    /// <param name="folderDeletion">Choix des dossiers proposés à la suppression ; par défaut les dossiers protégés de Windows.</param>
    /// <param name="mistralAvailable">Mistral Vibe installé : les menus proposent une session Mistral. Par défaut non.</param>
    public SidebarViewModel(WorkspaceStore store, AppSettings settings, IDialogs dialogs,
        IRecycleBin? recycleBin = null, FolderDeletion? folderDeletion = null, Func<bool>? mistralAvailable = null)
    {
        _mistralAvailable = mistralAvailable ?? (() => false);
        _store = store;
        _settings = settings;
        _dialogs = dialogs;
        _recycleBin = recycleBin;
        _folderDeletion = folderDeletion ?? new FolderDeletion();
        _moves = new SidebarMoves(this, store, dialogs);
        NewGroupCommand = new RelayCommand(() => NewGroup(SelectedGroupForNewItem()));
        NewProjectCommand = new RelayCommand(() => NewProject(SelectedGroupForNewItem()));
        NewSessionCommand = new RelayCommand(NewSessionFromToolbar);
        Filter.Changed += (_, _) =>
        {
            ClearMarks();
            ApplyFilter();
        };
        _text.PropertyChanged += OnLanguageChanged;
        _store.SessionRenamed += OnSessionRenamed;
        Dashboard = new DashboardViewModel(session => Select(session.Id));
        _resources = new SessionResources(NodesOf, Dashboard);
        Rebuild();
    }

    /// <summary>Recherche et filtres appliqués à l'arbre.</summary>
    public SidebarFilter Filter { get; } = new();

    /// <summary>L'arbre n'est pas vide mais rien ne correspond à la recherche ou aux filtres.</summary>
    public bool HasNoMatch
    {
        get => _hasNoMatch;
        private set => SetField(ref _hasNoMatch, value);
    }

    private void ApplyFilter() => HasNoMatch = !Filter.Apply(Nodes) && Nodes.Count > 0;

    /// <summary>Se désabonne du changement de langue (le traducteur est partagé par toute l'application) et du stockage.</summary>
    public void Dispose()
    {
        _text.PropertyChanged -= OnLanguageChanged;
        _store.SessionRenamed -= OnSessionRenamed;
    }

    /// <summary>Nouveau nom d'une session (choisi ou titre de Claude) affiché sans reconstruire l'arbre.</summary>
    private void OnSessionRenamed(object? sender, SessionRename rename)
    {
        foreach (var node in NodesOf(rename.Session))
            node.RefreshName();
        ApplyFilter();
        RefreshDashboard();
        if (_details is not null)
            RefreshDetails();
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Localizer.Revision))
            Rebuild();
    }

    public ObservableCollection<TreeNode> Nodes { get; } = [];

    public ICommand NewGroupCommand { get; }

    public ICommand NewProjectCommand { get; }

    public ICommand NewSessionCommand { get; }

    public bool IsEmpty => Nodes.Count == 0;

    /// <summary>Sessions archivées, les plus récentes d'abord, listées dans la rubrique "Archivées" en bas de la barre.</summary>
    public ObservableCollection<ArchivedSessionNode> ArchivedNodes { get; } = [];

    public bool HasArchived => ArchivedNodes.Count > 0;

    /// <summary>Titre de la rubrique des sessions archivées, avec leur nombre.</summary>
    public string ArchiveHeader => _text.Format("Archived ({0})", ArchivedNodes.Count);

    /// <summary>Rubrique des sessions archivées dépliée ; repliée au démarrage.</summary>
    public bool IsArchiveExpanded
    {
        get => _isArchiveExpanded;
        set => SetField(ref _isArchiveExpanded, value);
    }

    public TreeNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            var previous = _selectedNode;
            if (!SetField(ref _selectedNode, value))
                return;
            // L'arbre et la rubrique des archivées ont chacun leur sélection : une seule reste marquée.
            if (previous is not null)
                previous.IsSelected = false;
            if (value is not null)
                IsDashboardSelected = false;
            OnPropertyChanged(nameof(CurrentProjectName));
            OnPropertyChanged(nameof(CurrentProjectPath));
            RefreshDetails();
            if (value is SessionNode session)
            {
                _markAnchor = _markEnd = session.Item.Id;
                SessionSelected?.Invoke(this, session.Session);
            }
        }
    }

    /// <summary>Tableau de bord des sessions, ligne en tête de la barre latérale.</summary>
    public DashboardViewModel Dashboard { get; }

    /// <summary>Le tableau de bord est affiché dans la zone centrale ; le choisir désélectionne l'élément de l'arbre.</summary>
    public bool IsDashboardSelected
    {
        get => _isDashboardSelected;
        set
        {
            if (!SetField(ref _isDashboardSelected, value) || !value)
                return;
            if (_selectedNode is not null)
                _selectedNode.IsSelected = false;
            SelectedNode = null;
            RefreshDashboard();
        }
    }

    /// <summary>Cartes du tableau de bord relues : sessions de l'arbre dans son ordre, avec mémoire et contexte.</summary>
    public void RefreshDashboard() => Dashboard.Update([.. Nodes.SelectMany(n => n.SelfAndDescendants()).OfType<SessionNode>()
        .DistinctBy(n => n.Session.Id)
        .Select(n => new DashboardEntry(n.Session, _store.Workspace.PathOf(n.Project), _resources.MemoryOf(n.Session), _resources.ContextOf(n.Session)))]);

    /// <summary>
    /// Fiche du groupe, du projet ou de l'environnement sélectionné, affichée à la place du terminal ; null quand une
    /// session (ou rien) est sélectionnée.
    /// </summary>
    public ItemDetails? Details
    {
        get => _details;
        private set => SetField(ref _details, value);
    }

    internal void RefreshDetails() => Details = ItemDetails.For(_selectedNode, _store, this);

    /// <summary>Ouvre un fichier dans son éditeur (lien de la fiche).</summary>
    internal void RequestOpen(string path) => OpenRequested?.Invoke(this, path);

    /// <summary>Éditeur des permissions de Claude Code du projet, dans le dossier de configuration par défaut.</summary>
    internal void EditPermissions(string folder)
    {
        ClaudeCode.PermissionsEditor.Edit(_dialogs, Transcripts.TranscriptLocator.ConfigDirectory(), folder, null);
        RefreshDetails();
    }

    /// <summary>Nom du projet de l'élément sélectionné, pour le titre de la fenêtre.</summary>
    public string? CurrentProjectName => SelectedProject?.Name;

    /// <summary>Chemin du projet de l'élément sélectionné, groupes compris ("Client A/Projet A/Atelier"), pour le titre de la fenêtre.</summary>
    public string? CurrentProjectPath => SelectedProject is { } project ? _store.Workspace.PathOf(project, "/") : null;

    /// <summary>Chemin de la session, groupes et projet compris ("Client A / Projet A / Atelier / Réglage presseur").</summary>
    public string PathOf(Session session) => _store.Workspace.PathOf(session);

    /// <summary>Projet de l'élément sélectionné, y compris pour une session archivée (hors de l'arbre).</summary>
    private Project? SelectedProject => _selectedNode is SessionNode session ? session.Project : _selectedNode?.OwningProject?.Project;

    /// <summary>Une session est sélectionnée : la zone centrale l'affiche.</summary>
    public event EventHandler<Session>? SessionSelected;

    /// <summary>Lancer (ou reprendre) Claude Code pour la session : données dans <see cref="WorkspaceStore.GetLaunchInfo"/>.</summary>
    public event EventHandler<Session>? SessionStartRequested;

    /// <summary>Lancer une nouvelle session avec un premier message, envoyé dès que Claude Code accepte la saisie.</summary>
    public event EventHandler<(Session Session, string Prompt)>? SessionStartWithPromptRequested;

    /// <summary>Arrêter la session et libérer tous ses processus.</summary>
    public event EventHandler<Session>? SessionStopRequested;

    /// <summary>
    /// Déplacer une session (confirmé) : arrêt si elle tourne, déplacement de son historique et de son rattachement,
    /// puis reprise dans le nouveau dossier de travail et le nouvel environnement.
    /// </summary>
    public event EventHandler<SessionMove>? SessionMoveRequested;

    /// <summary>Changement de dossier d'un projet, fait par la zone centrale (sessions et historiques) ; sans elle, par le store.</summary>
    public event EventHandler<FolderChange>? ProjectFolderChangeRequested;

    /// <summary>Déplacement d'un environnement, fait par la zone centrale (sessions en cours) ; sans elle, par le store.</summary>
    public event EventHandler<EnvironmentMove>? EnvironmentMoveRequested;

    /// <summary>Ouvrir un fichier dans son éditeur, ou un dossier dans l'Explorateur (dossier et CLAUDE.md d'un groupe).</summary>
    public event EventHandler<string>? OpenRequested;

    internal void RequestSessionMove(SessionMove move) => SessionMoveRequested?.Invoke(this, move);

    /// <summary>Changement de dossier demandé à la zone centrale ; faux sans elle (le store s'en charge seul).</summary>
    internal bool RequestFolderChange(FolderChange change) => Request(ProjectFolderChangeRequested, change);

    /// <summary>Déplacement d'environnement demandé à la zone centrale ; faux sans elle (le store s'en charge seul).</summary>
    internal bool RequestEnvironmentMove(EnvironmentMove move) => Request(EnvironmentMoveRequested, move);

    private bool Request<T>(EventHandler<T>? handler, T request)
    {
        handler?.Invoke(this, request);
        return handler is not null;
    }

    /// <summary>L'état d'une session a changé (en cours, en attente de réponse, terminée).</summary>
    public event EventHandler<Session>? SessionStateChanged;

    /// <summary>
    /// Met à jour l'état d'une session (appelé par la zone centrale) et son indicateur.
    /// Une session terminée n'affiche plus ni mémoire ni contexte. Une session archivée relancée (saisie dans son
    /// historique) revient à sa place dans l'arbre.
    /// </summary>
    public void UpdateSessionState(Session session, SessionState state)
    {
        var changed = session.State != state;
        _store.SetState(session, state);
        if (state != SessionState.Ended && session.IsArchived)
        {
            _store.SetArchived(session, false);
            Rebuild();
        }
        if (state == SessionState.Ended)
            _resources.Forget(session);
        RefreshSession(session, changed);
        if (changed)
            SessionStateChanged?.Invoke(this, session);
    }

    /// <summary>
    /// Marque la session non vue (menu) ou vue (affichée, message envoyé) : sa pastille montre une réponse à lire. Une
    /// session active est réévaluée par la zone centrale (<see cref="SessionUnreadChanged"/>).
    /// </summary>
    public void SetUnread(Session session, bool unread)
    {
        if (session.Unread == unread)
            return;
        _store.SetUnread(session, unread);
        SessionUnreadChanged?.Invoke(this, session);
        RefreshSession(session, true);
    }

    /// <summary>Une session a été marquée vue ou non vue.</summary>
    public event EventHandler<Session>? SessionUnreadChanged;

    /// <summary>Lignes, filtres, détails et tableau de bord d'une session dont l'état montré a pu changer.</summary>
    private void RefreshSession(Session session, bool changed)
    {
        foreach (var node in NodesOf(session))
        {
            _resources.Show(node);
            node.RefreshState();
            node.RefreshDotState();
            node.Actions = SessionActions(session);
        }
        // Menu groupé des autres sessions de la sélection : le nombre de sessions à fermer a pu changer.
        if (_marked.Contains(session.Id))
            RefreshMarks();
        RefreshWaiting();
        if (Filter.States.Key is not null)
            ApplyFilter();
        if (changed && _details is not null)
            RefreshDetails();
        // État inchangé et carte déjà là : le tableau de bord n'a rien à relire.
        if (changed || !Dashboard.Shows(session.Id))
            RefreshDashboard();
    }

    /// <summary>Mémoire consommée par une session active, affichée à côté de son état.</summary>
    public void UpdateSessionMemory(Session session, long bytes) => _resources.UpdateMemory(session, bytes);

    /// <summary>Remplissage du contexte d'une session active (lu dans son fichier .jsonl), affiché après sa mémoire.</summary>
    public void UpdateSessionContext(Session session, double? percent) => _resources.UpdateContext(session, percent);

    /// <summary>Au moins une session attend une réponse ou une validation (signalé dans la barre des tâches).</summary>
    public bool HasWaitingSession
    {
        get => _hasWaitingSession;
        private set => SetField(ref _hasWaitingSession, value);
    }

    private void RefreshWaiting() =>
        HasWaitingSession = _store.Sessions.Any(s => s.State == SessionState.WaitingForInput);

    private IEnumerable<SessionNode> NodesOf(Session session) =>
        AllNodes().OfType<SessionNode>().Where(n => n.Session == session);

    /// <summary>Tous les noeuds : ceux de l'arbre, puis les sessions archivées.</summary>
    public IEnumerable<TreeNode> AllNodes() => Nodes.SelectMany(n => n.SelfAndDescendants()).Concat(ArchivedNodes);

    /// <summary>Reconstruit l'arbre et la rubrique des archivées à partir du stockage, en gardant la sélection.</summary>
    public void Rebuild(Guid? selectId = null)
    {
        var selected = selectId ?? _selectedNode?.Item.Id;
        _marked.IntersectWith(_store.Sessions.Select(s => s.Id));
        Nodes.Clear();
        foreach (var node in BuildChildren(_store.Workspace.Groups, _store.Workspace.Projects, null))
            Nodes.Add(node);
        ArchivedNodes.Clear();
        foreach (var (session, project, environment) in _store.ArchivedSessions())
            ArchivedNodes.Add(WithSessionInfo(new ArchivedSessionNode(session, project, environment, _settings.ExpandedNodes)));
        // Menu groupé à refaire une fois toutes les sessions marquées construites.
        if (_marked.Count > 1)
            RefreshMarks();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasArchived));
        OnPropertyChanged(nameof(ArchiveHeader));
        RefreshWaiting();
        Filter.RefreshChoices(_store.Workspace);
        ApplyFilter();
        RefreshDashboard();

        _selectedNode = null;
        Select(selected);
        if (_selectedNode is null)
        {
            Details = null;
            // Élément sélectionné disparu : la sélection vide est signalée (la zone centrale revient au texte d'attente).
            OnPropertyChanged(nameof(SelectedNode));
        }
    }

    /// <summary>
    /// Sélectionne l'élément (ses parents sont dépliés) ; une session sélectionnée est affichée. L'environnement unique
    /// d'un projet, non affiché, est représenté par son projet.
    /// </summary>
    public void Select(Guid? id)
    {
        var target = AllNodes().FirstOrDefault(n => n.Item.Id == id)
            ?? AllNodes().OfType<ProjectNode>().FirstOrDefault(p => p.SingleEnvironment?.Id == id);
        for (var parent = target?.Parent; parent is not null; parent = parent.Parent)
            parent.IsExpanded = true;
        if (target is ArchivedSessionNode)
            IsArchiveExpanded = true;
        if (target is not null)
            target.IsSelected = true;
        SelectedNode = target;
    }

    /// <summary>
    /// Actions d'un noeud : les principales, reprises sur sa fiche, puis Renommer et Supprimer. Les mêmes instances
    /// servent au menu et à la fiche.
    /// </summary>
    private void SetActions(TreeNode node, IReadOnlyList<MenuAction> main, bool canRename = true)
    {
        var rename = new MenuAction(_text["Rename"], () => Rename(node.Item));
        node.MainActions = main;
        // Crayon de la fiche : aussi pour un environnement (renommé dans son menu par "Modifier"), jamais pour "Non classées".
        node.RenameAction = node.Item is Group group && _store.IsUnclassified(group) ? null : rename;
        node.MoveToAction = node.Item switch
        {
            Group or Project when _moves.Targets(node.Item).Count > 1 => new(_text["Move to..."], () => _moves.MoveTo(node.Item)),
            EnvironmentProfile environment when _store.CanMoveEnvironment(environment)
                => new(_text["Move to..."], () => _moves.MoveEnvironment(environment)),
            _ => null,
        };
        node.ChangeFolderAction = node.Item is Project project ? new(_text["Change folder..."], () => _moves.ChangeFolder(project)) : null;
        node.Actions =
        [
            .. main,
            .. new[] { node.ChangeFolderAction, node.MoveToAction }.OfType<MenuAction>(),
            .. ShiftActions(node.Item),
            .. canRename ? [rename] : Array.Empty<MenuAction>(),
            new(_text["Delete"], () => Delete(node.Item)),
        ];
    }

    /// <summary>Monter et Descendre d'un groupe ou d'un projet, quand il peut changer de place parmi ses frères.</summary>
    private IEnumerable<MenuAction> ShiftActions(WorkspaceItem item)
    {
        if (item is not (Group or Project))
            yield break;
        if (_store.CanShift(item, -1))
            yield return new(_text["Move up"], () => Shift(item, -1));
        if (_store.CanShift(item, 1))
            yield return new(_text["Move down"], () => Shift(item, 1));
    }

    private void Shift(WorkspaceItem item, int delta)
    {
        _store.Shift(item, delta);
        Rebuild(item.Id);
    }

    /// <summary>Contenu d'un groupe ou de la racine : groupes, projets, puis "Non classées", toujours en dernier.</summary>
    private IEnumerable<TreeNode> BuildChildren(List<Group> groups, List<Project> projects, TreeNode? parent) =>
    [
        .. groups.Where(g => !_store.IsUnclassified(g)).Select(g => BuildGroup(g, parent)).Where(n => !OnlyArchived(n)),
        .. projects.Where(p => !OnlyArchived(p)).Select(p => BuildProject(p, parent)),
        .. groups.Where(_store.IsUnclassified).Select(g => BuildGroup(g, parent)).Where(n => !OnlyArchived(n)),
    ];

    /// <summary>
    /// Projet de "Non classées" (le groupe compris) dont toutes les sessions sont archivées : caché, ses sessions
    /// restent dans la rubrique "Archivées". Un projet sans aucune session reste affiché (projet tout juste créé).
    /// </summary>
    private bool OnlyArchived(Project project) =>
        _store.IsInUnclassified(project) && _store.SessionsInside(project).Count > 0 && _store.SessionsShownInside(project).Count == 0;

    /// <summary>Groupe de "Non classées" (lui compris) qui n'a plus rien à afficher, alors qu'il contient des sessions archivées.</summary>
    private bool OnlyArchived(GroupNode node) =>
        node.Item is Group group && (_store.IsUnclassified(group) || _store.IsInUnclassified(group))
        && node.Children.Count == 0 && _store.SessionsInside(group).Count > 0;

    /// <summary>Groupe : ses sessions libres d'abord, puis ses sous-groupes et ses projets.</summary>
    private GroupNode BuildGroup(Group group, TreeNode? parent)
    {
        var node = new GroupNode(group, parent, _settings.ExpandedNodes);
        var (freeSessions, environment) = FreeSessionsOf(group);
        node.NewSessionAction = new(_text["New session"], () => StartNewSession(freeSessions, environment));
        node.NewGroupAction = new(_text["New folder"], () => NewGroup(group));
        node.NewProjectAction = new(_text["New project"], () => NewProject(group));
        SetActions(node,
        [
            node.NewSessionAction,
            .. NewMistralSession(freeSessions, environment),
            new(_text["Open the sessions folder"], () => OpenRequested?.Invoke(this, _store.FreeSessionsFolder(group))),
            new(_text["Folder CLAUDE.md"], () => OpenRequested?.Invoke(this, _store.GroupClaudeFile(group))),
            node.NewGroupAction,
            node.NewProjectAction,
        ]);
        AddSessions(node, freeSessions, environment);
        foreach (var child in BuildChildren(group.Groups, group.Projects, node))
            node.Children.Add(child);
        return node;
    }

    /// <summary>
    /// Projet et ses environnements. Avec un seul environnement, l'étage n'est pas affiché : les sessions sont sous le
    /// projet et les actions de l'environnement dans son menu. Le bouton "+" du projet lance une session dans son
    /// premier environnement, celui créé avec lui.
    /// </summary>
    private ProjectNode BuildProject(Project project, TreeNode? parent)
    {
        var node = new ProjectNode(project, parent, _settings.ExpandedNodes);
        var newEnvironment = new MenuAction(_text["New environment"], () => NewEnvironment(project));
        var first = project.Environments[0];
        node.NewSessionAction = new(_text["New session"], () => StartNewSession(project, first));
        if (node.SingleEnvironment is not null)
        {
            SetActions(node,
            [
                node.NewSessionAction,
                .. NewMistralSession(project, first),
                new(_text["Edit environment"], () => EditEnvironment(first)),
                newEnvironment,
            ]);
            AddSessions(node, project, first);
            return node;
        }
        SetActions(node, [newEnvironment]);
        foreach (var environment in project.Environments)
        {
            var environmentNode = new EnvironmentNode(environment, node, _settings.ExpandedNodes);
            SetActions(environmentNode,
            [
                new(_text["New session"], () => StartNewSession(project, environment)),
                .. NewMistralSession(project, environment),
                new(_text["Edit"], () => EditEnvironment(environment)),
            ], canRename: false);
            AddSessions(environmentNode, project, environment);
            node.Children.Add(environmentNode);
        }
        return node;
    }

    private void AddSessions(TreeNode parent, Project project, EnvironmentProfile environment)
    {
        foreach (var session in _store.SessionsOf(environment))
            parent.Children.Add(WithSessionInfo(new SessionNode(session, parent, project, environment, _settings.ExpandedNodes)));
    }

    /// <summary>Actions, mémoire et contexte d'un noeud de session nouvellement construit.</summary>
    private T WithSessionInfo<T>(T node) where T : SessionNode
    {
        node.IsMarked = _marked.Contains(node.Session.Id);
        node.Actions = SessionActions(node.Session);
        _resources.Show(node);
        return node;
    }

    /// <summary>
    /// Double-clic : sur un environnement, ou sur un projet qui n'en a qu'un, lance une nouvelle session dans cet
    /// environnement. Faux pour les autres éléments (le double-clic garde son effet habituel).
    /// </summary>
    public bool Open(TreeNode node)
    {
        var target = node switch
        {
            ProjectNode { SingleEnvironment: { } single } project => (project.Project, single),
            EnvironmentNode environment => (environment.Project, environment.Environment),
            _ => default,
        };
        if (target.Item2 is null)
            return false;
        StartNewSession(target.Item1, target.Item2);
        return true;
    }

    /// <summary>
    /// Ctrl+N : nouvelle session dans le projet de l'élément sélectionné, dans l'environnement de la session ou de
    /// l'environnement sélectionnés, sinon dans le premier du projet. Sur un groupe ou une de ses sessions libres,
    /// nouvelle session libre du groupe. Faux sans projet ni groupe sélectionné.
    /// </summary>
    public bool NewSessionInSelectedProject()
    {
        var target = _selectedNode switch
        {
            SessionNode session => (session.Project, session.Environment),
            EnvironmentNode environment => (environment.Project, environment.Environment),
            GroupNode group => FreeSessionsOf(group.Group),
            _ => SelectedProject is { Environments: [var first, ..] } project ? (project, first) : default,
        };
        if (target.Item2 is null)
            return false;
        StartNewSession(target.Item1, target.Item2);
        return true;
    }

    /// <summary>
    /// Bouton "Nouvelle session" de la barre latérale : session libre du groupe "Non classées" (créé s'il n'existe
    /// pas), quelle que soit la sélection. Les boutons des lignes et Ctrl+N lancent la session dans l'élément choisi.
    /// </summary>
    private void NewSessionFromToolbar()
    {
        var (project, environment) = FreeSessionsOf(_store.UnclassifiedGroup(_text["Unclassified"]));
        StartNewSession(project, environment);
    }

    /// <summary>
    /// Session demandée sur un dossier (menu contextuel de l'Explorateur) : nouvelle session du projet du dossier ;
    /// sans projet, l'utilisateur choisit de créer le projet (nom demandé, rangé sous le projet classé le plus proche
    /// au-dessus) ou une session libre (projet du dossier rangé dans "Non classées"). Rien si le dossier n'existe pas.
    /// </summary>
    public Session? OpenFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            _dialogs.ShowError("HAICtor", _text.Format("Folder not found: {0}", folder));
            return null;
        }
        var project = _store.ProjectOfFolder(folder);
        if (project is null)
        {
            var leaf = ClaudeApp.ClaudeAppSync.LeafName(folder);
            switch (_dialogs.Choose(_text["Open in HAICtor"], _text.Format("No HAICtor project for this folder yet:\n{0}", folder),
                ["Create the project", "Free session"]))
            {
                case 0:
                    if (_dialogs.AskText(_text["New project"], _text["Project name"], leaf) is not { } name)
                        return null;
                    project = ClaudeApp.ClaudeAppSync.AddNewProject(_store, folder, "", name);
                    break;
                case 1:
                    project = ClaudeApp.ClaudeAppSync.AddNewProject(_store, folder, "", classify: false);
                    break;
                default:
                    return null;
            }
        }
        return StartNewSession(project, project.Environments[0]);
    }

    /// <summary>Projet caché et environnement des sessions libres du groupe (<see cref="Group.FreeSessions"/>).</summary>
    internal static (Project Project, EnvironmentProfile Environment) FreeSessionsOf(Group group) =>
        (group.FreeSessions, group.FreeSessions.Environments[0]);

    /// <summary>
    /// Ctrl+Tab (<paramref name="step"/> 1) ou Ctrl+Maj+Tab (-1) : session ouverte suivante ou précédente dans l'ordre
    /// de l'arbre, en boucle. Faux sans session ouverte.
    /// </summary>
    public bool SelectOpenSession(int step)
    {
        var open = AllNodes().OfType<SessionNode>()
            .Where(node => node is not ArchivedSessionNode && IsOpen(node.Session)).ToList();
        if (open.Count == 0)
            return false;
        var index = open.FindIndex(node => node == _selectedNode);
        var next = index < 0 ? (step > 0 ? 0 : open.Count - 1) : ((index + step) % open.Count + open.Count) % open.Count;
        Select(open[next].Item.Id);
        return true;
    }

    /// <summary>Menu d'une session : celui de la sélection multiple si elle en fait partie, sinon le sien.</summary>
    private IReadOnlyList<MenuAction> SessionActions(Session session) =>
        _marked.Count > 1 && _marked.Contains(session.Id) ? MarkedActions() : OwnActions(session);

    /// <summary>Menu d'une seule session : celui d'une session archivée se limite à Restaurer et Supprimer.</summary>
    private IReadOnlyList<MenuAction> OwnActions(Session session) => session.IsArchived
        ? [new(_text["Restore"], () => Restore(session)), new(_text["Delete"], () => Delete(session))]
        :
        [
            IsOpen(session)
                ? new(_text["Stop"], () => SessionStopRequested?.Invoke(this, session))
                : new(_text[session.NeverStarted ? "Start" : "Resume"], () => SessionStartRequested?.Invoke(this, session)),
            new(_text["Remote Control"], session.RemoteControl, enabled => _store.SetRemoteControl(session, enabled)),
            .. session.ShownState() == SessionState.Finished
                ? Array.Empty<MenuAction>()
                : [new(_text["Mark as unread"], () => SetUnread(session, true))],
            new(_text["Rename"], () => Rename(session)),
            new(_text["Archive"], () => Archive(session)),
            new(_text["Delete"], () => Delete(session)),
        ];

    /// <summary>
    /// Range la session dans la rubrique "Archivées" (arrêtée d'abord si elle tourne). Si elle était sélectionnée, la
    /// sélection passe à son parent.
    /// </summary>
    private void Archive(Session session)
    {
        if (IsOpen(session))
            SessionStopRequested?.Invoke(this, session);
        Guid? selectId = _selectedNode?.Item == session ? ParentIdOf(session) : null;
        _store.SetArchived(session, true);
        Rebuild(selectId);
    }

    /// <summary>Remet la session archivée à sa place dans l'arbre, sélectionnée.</summary>
    private void Restore(Session session)
    {
        _store.SetArchived(session, false);
        Rebuild(session.Id);
    }

    /// <summary>Identifiant du parent de l'élément dans l'arbre, pour y reporter la sélection (vide : aucune sélection).</summary>
    private Guid ParentIdOf(WorkspaceItem item) => AllNodes().FirstOrDefault(n => n.Item == item)?.Parent?.Item.Id ?? Guid.Empty;

    /// <summary>Groupe où créer un élément depuis la barre d'outils : le groupe sélectionné ou celui du projet sélectionné.</summary>
    private Group? SelectedGroupForNewItem()
    {
        for (var node = _selectedNode; node is not null; node = node.Parent)
        {
            if (node is GroupNode group)
                return group.Group;
        }
        return null;
    }

    /// <summary>
    /// Nouveau groupe : nom et emplacement (premier niveau ou un groupe existant), <paramref name="parent"/> proposé
    /// d'avance. Il se range en fin de liste de son parent, avant "Non classées".
    /// </summary>
    private void NewGroup(Group? parent)
    {
        var groups = _store.Workspace.AllGroups().ToList();
        var places = groups.Select(g => _store.Workspace.PathOf(g)).Prepend(_text["(top level)"]).ToList();
        if (_dialogs.AskNameAndPlace(_text["New folder"], _text["Folder name"], _text["Location"], places,
                parent is null ? 0 : groups.IndexOf(parent) + 1) is { } answer)
            Rebuild(_store.AddGroup(answer.Place > 0 ? groups[answer.Place - 1] : null, answer.Name).Id);
    }

    private void NewProject(Group? parent)
    {
        var folder = _dialogs.ChooseFolder(_text["Project folder"], _settings.LastFolder);
        if (folder is null)
            return;
        _settings.LastFolder = folder;
        var name = _dialogs.AskText(_text["New project"], _text["Project name"], Path.GetFileName(folder.TrimEnd('\\', '/')));
        if (name is not null)
            Rebuild(_store.AddProject(parent, name, folder).Id);
    }

    private void NewEnvironment(Project project)
    {
        if (AskEnvironment(_text["New environment"], "Local", "") is var (name, variables))
            Rebuild(_store.AddEnvironment(project, name, variables).Id);
    }

    private void EditEnvironment(EnvironmentProfile environment)
    {
        var current = EnvironmentVariablesText.Format(environment.Variables);
        if (AskEnvironment(_text["Edit environment"], environment.Name, current) is var (name, variables))
        {
            _store.UpdateEnvironment(environment, name, variables);
            Rebuild(environment.Id);
        }
    }

    /// <summary>Saisie d'un environnement, redemandée tant qu'une ligne de variable est incorrecte.</summary>
    private (string, Dictionary<string, string>)? AskEnvironment(string title, string name, string variablesText)
    {
        while (_dialogs.EditEnvironment(title, name, variablesText) is var (newName, newText))
        {
            var variables = EnvironmentVariablesText.Parse(newText, out var errorLine);
            if (variables is not null)
                return (newName, variables);
            _dialogs.ShowError(title, _text.Format("Line {0}: expected NAME=value.", errorLine));
            (name, variablesText) = (newName, newText);
        }
        return null;
    }

    /// <summary>
    /// Nouvelle session lancée et sélectionnée, nommée <paramref name="name"/> ou, sans nom, d'après sa date de
    /// création (nom remplacé ensuite par le titre de la session). <paramref name="prompt"/> : premier message envoyé à
    /// Claude Code dès qu'il accepte la saisie.
    /// </summary>
    public Session StartNewSession(Project project, EnvironmentProfile environment, string? name = null, string? prompt = null,
        SessionProvider provider = SessionProvider.Claude)
    {
        var chosen = !string.IsNullOrWhiteSpace(name);
        var session = _store.AddSession(project, environment,
            chosen ? name!.Trim() : _text.Format("Session {0}", DateTime.Now.ToString("g", CultureInfo.CurrentCulture)), nameChosen: chosen,
            provider: provider);
        Rebuild(session.Id);
        if (string.IsNullOrWhiteSpace(prompt))
            SessionStartRequested?.Invoke(this, session);
        else
            SessionStartWithPromptRequested?.Invoke(this, (session, prompt));
        return session;
    }

    private readonly Func<bool> _mistralAvailable;

    /// <summary>Entrée de menu d'une nouvelle session Mistral Vibe, aucune si Vibe n'est pas installé.</summary>
    private IEnumerable<MenuAction> NewMistralSession(Project project, EnvironmentProfile environment) =>
        _mistralAvailable()
            ? [new(_text["New Mistral session"], () => StartNewSession(project, environment, provider: SessionProvider.Mistral))]
            : [];

    /// <summary>
    /// Copie de <paramref name="source"/> sur la copie de son .jsonl <paramref name="claudeSessionId"/>, rangée sous
    /// elle, lancée et sélectionnée.
    /// </summary>
    public Session StartDuplicate(Session source, Guid claudeSessionId)
    {
        var session = _store.DuplicateSession(source, claudeSessionId, _text.Format("{0} (copy)", source.Name));
        Rebuild(session.Id);
        SessionStartRequested?.Invoke(this, session);
        return session;
    }

    /// <summary>Arrête la session comme l'utilisateur : Claude Code arrêté, session gardée dans l'arbre.</summary>
    public void StopSession(Session session) => SessionStopRequested?.Invoke(this, session);

    private void Rename(WorkspaceItem item)
    {
        var name = _dialogs.AskText(_text["Rename"], _text["New name"], item.Name);
        if (name is not null && name != item.Name)
        {
            _store.Rename(item, name);
            Rebuild(item.Id);
        }
    }

    private void Delete(WorkspaceItem item)
    {
        var sessions = _store.SessionsInside(item);
        var kind = _text[item switch
        {
            Group => "the folder",
            Project => "the project",
            EnvironmentProfile => "the environment",
            _ => "the session",
        }];
        var folders = FoldersToOffer(item);
        var message = _text.Format("Delete {0} \"{1}\"?", kind, item.Name);
        if (item is not Session && sessions.Count > 0)
            message += Environment.NewLine + _text.Format("{0} session(s) will be removed from the list.", sessions.Count);
        if (folders is not null)
            message += Environment.NewLine + _text[item is Group
                ? "You will then be asked whether to also delete the folders of its projects from the disk."
                : "You will then be asked whether to also delete its folder from the disk."];
        else if (item is not Session)
            message += Environment.NewLine + _text["The files on disk are not deleted."];
        if (!_dialogs.Confirm(_text["Delete"], message))
            return;
        foreach (var session in sessions.Where(IsOpen))
            SessionStopRequested?.Invoke(this, session);
        var parentId = ParentIdOf(item);
        _store.Delete(item);
        Rebuild(parentId);
        if (folders is not null)
            OfferFolderDeletion(item, folders);
    }

    /// <summary>
    /// Dossiers d'un projet ou des projets d'un groupe qu'on peut proposer d'envoyer à la Corbeille ; null sans
    /// Corbeille, pour un environnement ou une session, ou si aucun dossier ne peut l'être.
    /// </summary>
    private FolderChoice? FoldersToOffer(WorkspaceItem item)
    {
        if (_recycleBin is null || item is not (Group or Project))
            return null;
        var deleted = _store.ProjectsInside(item);
        var remaining = _store.Workspace.AllProjects().Except(deleted).Select(p => p.Folder);
        var choice = _folderDeletion.Choose(deleted.Select(p => p.Folder), remaining);
        return choice.Proposed.Count > 0 ? choice : null;
    }

    /// <summary>
    /// Après la suppression d'un projet ou d'un groupe : propose (Non par défaut) d'envoyer ses dossiers à la Corbeille.
    /// Un dossier qui n'a pas pu y aller est signalé, le projet reste retiré de la liste.
    /// </summary>
    private void OfferFolderDeletion(WorkspaceItem item, FolderChoice folders)
    {
        var lines = new List<string>();
        if (item is Group)
        {
            lines.Add(_text["Also delete the folders of its projects from the disk?"]);
            lines.AddRange(folders.Proposed.Select(BulletLine));
            if (folders.Kept.Count > 0)
            {
                lines.Add(_text["These folders stay on the disk:"]);
                lines.AddRange(folders.Kept.Select(BulletLine));
            }
        }
        else
        {
            lines.Add(_text.Format("Also delete the folder {0} from the disk?", folders.Proposed[0]));
        }
        // Projets restants qui utilisent le même dossier (doublon, par exemple dans "Non classées") : ils restent dans la liste.
        var sharing = _store.Workspace.AllProjects()
            .Where(p => folders.Proposed.Any(f => FolderPath.AreSame(f, p.Folder)))
            .Select(p => BulletLine(_store.Workspace.PathOf(p)))
            .ToList();
        if (sharing.Count > 0)
        {
            lines.Add(_text["These projects use the same folder and stay in the list:"]);
            lines.AddRange(sharing);
        }
        lines.Add(_text[item is Group
            ? "The folders go to the Recycle Bin, they are not deleted permanently."
            : "The folder goes to the Recycle Bin, it is not deleted permanently."]);
        if (!_dialogs.AskYesNo(_text["Delete"], string.Join(Environment.NewLine, lines)))
            return;
        var failures = new List<string>();
        foreach (var folder in folders.Proposed)
        {
            try
            {
                _recycleBin!.SendToRecycleBin(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
                or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                failures.Add(BulletLine(_text.Format("{0}: {1}", folder, ex.Message)));
            }
        }
        if (failures.Count == 0)
            return;
        _dialogs.ShowError(_text["Delete"], string.Join(Environment.NewLine,
        [
            _text["These folders could not be sent to the Recycle Bin:"],
            .. failures,
            _text[item is Group ? "The projects stay removed from the list." : "The project stays removed from the list."],
        ]));
    }

    private static string BulletLine(string text) => "- " + text;

    /// <summary>
    /// Dépôt accepté : un groupe ou un projet dans un groupe, sur la zone vide (racine, cible null), ou juste avant ou
    /// après un groupe ou un projet, sans mettre un groupe dans lui-même ni dans un de ses descendants et sans rien placer
    /// après "Non classées". Une session dans un autre environnement, une de ses sessions, un autre projet ou un groupe
    /// (elle devient une session libre du groupe).
    /// </summary>
    public bool CanDrop(TreeNode source, TreeNode? target, DropPlacement placement = DropPlacement.Inside) => source switch
    {
        SessionNode { IsMarked: true } when _marked.Count > 1 => placement == DropPlacement.Inside
            && MarkedMoves(target).Count > 0,
        SessionNode session => placement == DropPlacement.Inside
            && !session.Session.IsArchived
            && SidebarMoves.SessionDestination(session, target) is not null,
        GroupNode or ProjectNode => Destination(source, target, placement) is { } destination
            && _store.CanMove(source.Item, destination.Parent, destination.Index),
        _ => false,
    };

    /// <summary>Range un groupe ou un projet, ou déplace une session après confirmation.</summary>
    public void Drop(TreeNode source, TreeNode? target, DropPlacement placement = DropPlacement.Inside)
    {
        if (!CanDrop(source, target, placement))
            return;
        if (source is SessionNode { IsMarked: true } && _marked.Count > 1)
        {
            _moves.MoveSessions(MarkedMoves(target), grouped: true);
            return;
        }
        if (source is SessionNode session)
        {
            _moves.MoveSessions([(session.Session, SidebarMoves.SessionDestination(session, target)!.Value)], grouped: false);
            return;
        }
        var destination = Destination(source, target, placement)!.Value;
        _store.Move(source.Item, destination.Parent, destination.Index);
        Rebuild(source.Item.Id);
    }

    /// <summary>
    /// Groupe d'arrivée (null : racine) et place d'un groupe ou d'un projet déposé (null : en fin de liste), null si la
    /// cible ne convient pas.
    /// </summary>
    private (Group? Parent, int? Index)? Destination(TreeNode source, TreeNode? target, DropPlacement placement)
    {
        if (target is null)
            return (null, null);
        if (placement == DropPlacement.Inside)
            return target is GroupNode group ? (group.Group, null) : null;
        if (target is not (GroupNode or ProjectNode)
            || placement == DropPlacement.After && target.Item is Group near && _store.IsUnclassified(near))
            return null;
        return ((target.Parent as GroupNode)?.Group, _store.IndexNear(source.Item, target.Item, placement == DropPlacement.After));
    }

    // Sélection multiple : sessions choisies par Ctrl+clic ou Maj+clic, menu et glisser-déposer groupés.

    /// <summary>Nombre de sessions de la sélection multiple.</summary>
    public int MarkedCount => _marked.Count;

    /// <summary>
    /// Ctrl+clic sur une session : l'ajoute à la sélection multiple ou l'en retire. Au premier Ctrl+clic, la session
    /// affichée en fait partie, comme dans l'Explorateur. La session affichée ne change pas.
    /// </summary>
    public void ToggleMark(SessionNode node)
    {
        if (_marked.Count == 0 && _selectedNode is SessionNode current)
            _marked.Add(current.Session.Id);
        if (!_marked.Add(node.Session.Id))
            _marked.Remove(node.Session.Id);
        _markAnchor = _markEnd = node.Session.Id;
        RefreshMarks();
    }

    /// <summary>
    /// Maj+clic sur une session : la sélection multiple devient les sessions affichées entre la dernière session
    /// cliquée et celle-ci, dans la même liste (arbre ou archivées). La session affichée ne change pas.
    /// </summary>
    public void ExtendMarks(SessionNode node)
    {
        var shown = ShownSessions(node is ArchivedSessionNode);
        var anchor = shown.FindIndex(n => n.Session.Id == _markAnchor);
        var target = shown.IndexOf(node);
        _marked.Clear();
        if (anchor < 0 || target < 0)
            _marked.Add(node.Session.Id);
        else
            _marked.UnionWith(shown[Math.Min(anchor, target)..(Math.Max(anchor, target) + 1)].Select(n => n.Session.Id));
        _markEnd = node.Session.Id;
        RefreshMarks();
    }

    /// <summary>
    /// Maj+flèche : déplace d'une session affichée (step = -1 ou +1) le bout de la sélection multiple, dans l'arbre ou
    /// dans les archivées, comme un Maj+clic sur cette session. Rend la session atteinte, ou null si rien ne part
    /// d'une session de cette liste.
    /// </summary>
    public SessionNode? ExtendMarksBy(int step, bool archived)
    {
        var shown = ShownSessions(archived);
        var end = shown.FindIndex(n => n.Session.Id == _markEnd);
        if (end < 0 || shown.FindIndex(n => n.Session.Id == _markAnchor) < 0
            || (_marked.Count == 0 && _selectedNode is not SessionNode))
            return null;
        var target = shown[Math.Clamp(end + step, 0, shown.Count - 1)];
        ExtendMarks(target);
        return target;
    }

    /// <summary>Sessions visibles à l'écran, dans l'ordre, de l'arbre ou de la rubrique des archivées.</summary>
    private List<SessionNode> ShownSessions(bool archived) =>
        (archived ? ArchivedNodes.Cast<SessionNode>() : Nodes.SelectMany(n => n.SelfAndDescendants()).OfType<SessionNode>())
            .Where(IsOnScreen)
            .ToList();

    /// <summary>Vide la sélection multiple (clic simple, Échap, recherche ou filtre changés, action groupée faite).</summary>
    public void ClearMarks()
    {
        _markEnd = _markAnchor;
        if (_marked.Count == 0)
            return;
        _marked.Clear();
        RefreshMarks();
    }

    /// <summary>Noeud visible à l'écran : ni caché par la recherche ou les filtres, ni dans un parent replié.</summary>
    private static bool IsOnScreen(TreeNode node)
    {
        if (!node.IsVisible)
            return false;
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (!parent.IsVisible || !parent.IsExpanded)
                return false;
        }
        return true;
    }

    /// <summary>Marque et menu de chaque session après un changement de la sélection multiple.</summary>
    private void RefreshMarks()
    {
        var nodes = AllNodes().OfType<SessionNode>().ToList();
        // Toutes les marques d'abord : le menu groupé compte les sessions marquées.
        foreach (var node in nodes)
            node.IsMarked = _marked.Contains(node.Session.Id);
        foreach (var node in nodes)
            node.Actions = SessionActions(node.Session);
        OnPropertyChanged(nameof(MarkedCount));
    }

    /// <summary>Sessions de la sélection multiple, dans l'ordre de l'arbre puis des archivées.</summary>
    private List<Session> MarkedSessions() =>
        AllNodes().OfType<SessionNode>().Where(n => n.IsMarked).Select(n => n.Session).Distinct().ToList();

    internal static bool IsOpen(Session session) => session.State != SessionState.Ended;

    /// <summary>Menu groupé : Fermer, Archiver, Restaurer selon l'état des sessions choisies, puis Supprimer.</summary>
    private IReadOnlyList<MenuAction> MarkedActions()
    {
        var sessions = MarkedSessions();
        var open = sessions.Count(IsOpen);
        var archived = sessions.Count(s => s.IsArchived);
        var actions = new List<MenuAction>();
        if (open > 0)
            actions.Add(new(_text.Format("Stop ({0})", open), CloseMarked));
        if (archived < sessions.Count)
            actions.Add(new(_text.Format("Archive ({0})", sessions.Count - archived), ArchiveMarked));
        if (archived > 0)
            actions.Add(new(_text.Format("Restore ({0})", archived), RestoreMarked));
        actions.Add(new(_text.Format("Delete ({0})", sessions.Count), DeleteMarked));
        return actions;
    }

    /// <summary>Arrête les sessions choisies qui tournent ; la sélection multiple reste.</summary>
    private void CloseMarked()
    {
        foreach (var session in MarkedSessions().Where(IsOpen))
            SessionStopRequested?.Invoke(this, session);
    }

    /// <summary>
    /// Archive les sessions choisies (arrêtées d'abord). Si la session affichée en fait partie, la sélection passe à
    /// son parent.
    /// </summary>
    private void ArchiveMarked()
    {
        var sessions = MarkedSessions().Where(s => !s.IsArchived).ToList();
        foreach (var session in sessions.Where(IsOpen))
            SessionStopRequested?.Invoke(this, session);
        var selectId = SelectionAfterRemoving(sessions);
        foreach (var session in sessions)
            _store.SetArchived(session, true);
        _marked.Clear();
        Rebuild(selectId);
    }

    /// <summary>Remet les sessions archivées choisies à leur place dans l'arbre.</summary>
    private void RestoreMarked()
    {
        foreach (var session in MarkedSessions().Where(s => s.IsArchived))
            _store.SetArchived(session, false);
        _marked.Clear();
        Rebuild();
    }

    /// <summary>Supprime les sessions choisies après une seule confirmation qui les liste.</summary>
    private void DeleteMarked()
    {
        var sessions = MarkedSessions();
        var message = string.Join(Environment.NewLine,
            [_text.Format("Delete {0} sessions?", sessions.Count), .. SessionLines(sessions)]);
        if (!_dialogs.Confirm(_text["Delete"], message))
            return;
        foreach (var session in sessions.Where(IsOpen))
            SessionStopRequested?.Invoke(this, session);
        var selectId = SelectionAfterRemoving(sessions);
        foreach (var session in sessions)
            _store.Delete(session);
        _marked.Clear();
        Rebuild(selectId);
    }

    /// <summary>
    /// Élément à sélectionner quand des sessions quittent l'arbre : le parent de la session affichée si elle en fait
    /// partie, sinon null (la sélection actuelle reste).
    /// </summary>
    private Guid? SelectionAfterRemoving(IReadOnlyCollection<Session> sessions) =>
        _selectedNode?.Item is Session shown && sessions.Contains(shown) ? ParentIdOf(shown) : null;

    /// <summary>Noms des sessions en liste à puces pour une confirmation, limitée à 15 lignes.</summary>
    internal IEnumerable<string> SessionLines(IReadOnlyList<Session> sessions)
    {
        const int MaxLines = 15;
        foreach (var session in sessions.Take(MaxLines))
            yield return BulletLine(session.Name);
        if (sessions.Count > MaxLines)
            yield return _text.Format("... and {0} more", sessions.Count - MaxLines);
    }

    /// <summary>
    /// Sessions choisies (hors archivées) qui changeraient de place si elles étaient déposées sur la cible, avec leur
    /// arrivée.
    /// </summary>
    private List<(Session Session, (Project Project, EnvironmentProfile Environment) Destination)> MarkedMoves(TreeNode? target) =>
        AllNodes().OfType<SessionNode>()
            .Where(n => n.IsMarked && !n.Session.IsArchived)
            .Select(n => (n.Session, Destination: SidebarMoves.SessionDestination(n, target)))
            .Where(m => m.Destination is not null)
            .Select(m => (m.Session, m.Destination!.Value))
            .ToList();
}
