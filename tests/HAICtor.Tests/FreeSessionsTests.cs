using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>
/// Sessions libres d'un groupe : création (menu, Ctrl+N, bouton "+", barre d'outils), dossier du groupe, place dans
/// l'arbre, fichier des sessions, glisser-déposer et suppression du groupe.
/// </summary>
public sealed class FreeSessionsTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public FreeSessionsTests()
    {
        Paths = new AppPaths(Path.Combine(_temp.Path, "haictor"));
        Store = new WorkspaceStore(Paths) { DefaultLaunchOptions = () => General };
        Clients = Store.AddGroup(null, "Clients");
        Site = Store.AddGroup(Clients, "Site");
        Ligne = Store.AddProject(Clients, "Ligne", Folder("Ligne"));
        Sidebar = new SidebarViewModel(Store, new AppSettings(), Dialogs, RecycleBin, new FolderDeletion([Folder("Profil")]));
        Sidebar.SessionStartRequested += (_, session) => Started.Add(session);
        Sidebar.SessionMoveRequested += (_, move) => Moves.Add(move);
        Sidebar.OpenRequested += (_, path) => Opened.Add(path);
    }

    private static SessionOptions General { get; } = new() { PermissionMode = PermissionMode.Auto, Effort = "max" };
    private AppPaths Paths { get; }
    private WorkspaceStore Store { get; }
    private ScriptedDialogs Dialogs { get; } = new();
    private FakeRecycleBin RecycleBin { get; } = new();
    private SidebarViewModel Sidebar { get; }
    private Group Clients { get; }
    private Group Site { get; }
    private Project Ligne { get; }
    private List<Session> Started { get; } = [];
    private List<SessionMove> Moves { get; } = [];
    private List<string> Opened { get; } = [];

    public void Dispose()
    {
        Sidebar.Dispose();
        _temp.Dispose();
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_temp.Path, name)).FullName;

    private TreeNode Node(WorkspaceItem item) => Sidebar.AllNodes().First(n => n.Item == item);

    private void Run(WorkspaceItem item, string action) =>
        Node(item).Actions.Single(a => a.Header == action).Command.Execute(null);

    [Fact]
    public void NewSession_InAGroup_StartsInTheGroupFolder_AboveSubgroupsAndProjects()
    {
        Run(Clients, "New session");

        var session = Assert.Single(Started);
        Assert.Equal(Clients.Id, session.ProjectId);
        var groupNode = Node(Clients);
        var sessionNode = Assert.IsType<SessionNode>(groupNode.Children[0]);
        Assert.Equal((session, true), (sessionNode.Session, sessionNode.IsFreeSession));
        Assert.Equal(["Site", "Ligne"], groupNode.Children.Skip(1).Select(n => n.Name));
        Assert.Same(sessionNode, Sidebar.SelectedNode);
        Assert.Equal("Clients", Sidebar.CurrentProjectPath);
        Assert.StartsWith("Clients / Session ", Sidebar.PathOf(session));

        // Dossier du groupe dans les données locales de HAICtor, créé au lancement, et réglage général des nouvelles sessions.
        var folder = Path.Combine(Paths.LocalDataDirectory, "Groupes", Clients.Id.ToString());
        Assert.False(Directory.Exists(folder));
        var launch = Store.GetLaunchInfo(session);
        Assert.Equal((folder, false, General), (launch.WorkingDirectory, launch.Resume, launch.Options));
        Assert.True(Directory.Exists(folder));
        Store.SetLaunchOptions(session, new SessionOptions { Effort = "low" });
        Assert.Null(Clients.FreeSessions.Environments[0].LaunchOptions);
        Assert.Equal(General, Store.LaunchOptionsOf(Clients.FreeSessions.Environments[0]));

        // Les sessions libres d'un même groupe partagent son dossier, celles d'un sous-groupe ont le leur.
        Run(Clients, "New session");
        Run(Site, "New session");
        Assert.Equal(folder, Store.GetLaunchInfo(Started[1]).WorkingDirectory);
        Assert.Equal(Paths.GroupSessionsDirectory(Site.Id), Store.GetLaunchInfo(Started[2]).WorkingDirectory);
        Assert.Single(Store.SessionsShownInside(Site));
        Assert.Equal(3, Store.SessionsShownInside(Clients).Count);
    }

    [Fact]
    public void CtrlN_PlusButton_AndToolbar_FollowTheSelection()
    {
        Assert.False(Sidebar.NewSessionInSelectedProject());

        Sidebar.Select(Site.Id);
        Assert.True(Sidebar.NewSessionInSelectedProject());
        Assert.Equal(Site.Id, Started[0].EnvironmentId);
        // Sur une session libre : nouvelle session libre du même groupe.
        Assert.True(Sidebar.NewSessionInSelectedProject());
        Assert.Equal(Site.Id, Started[1].EnvironmentId);

        // Bouton "+" : session libre du groupe, ou session dans le premier environnement du projet.
        var distant = Store.AddEnvironment(Ligne, "Distant", []);
        Sidebar.Rebuild();
        Node(Clients).NewSessionAction!.Command.Execute(null);
        Node(Ligne).NewSessionAction!.Command.Execute(null);
        Assert.Equal([Clients.Id, Ligne.Environments[0].Id], Started.Skip(2).Select(s => s.EnvironmentId));
        Assert.NotEqual(distant.Id, Started[3].EnvironmentId);
        Assert.All(Sidebar.AllNodes().Where(n => n is not (GroupNode or ProjectNode)), n => Assert.Null(n.NewSessionAction));
        Assert.Equal("New session", Node(Ligne).NewSessionAction!.Header);
        // Bouton "nouveau projet" sur les groupes seulement.
        Assert.All(Sidebar.AllNodes(), n => Assert.Equal(n is GroupNode, n.NewProjectAction is not null));

        // Barre d'outils, même avec une sélection : session libre de "Non classées", créé pour l'occasion.
        Sidebar.Select(Site.Id);
        Sidebar.NewSessionCommand.Execute(null);
        var unclassified = Store.Workspace.Groups.Last();
        Assert.True(Store.IsUnclassified(unclassified));
        Assert.Equal(unclassified.Id, Started[4].ProjectId);
        Assert.Same(Started[4], ((SessionNode)Node(unclassified).Children[0]).Session);
    }

    [Fact]
    public void SessionsFile_KeepsItsFormat_AndTheGroupFollowsItsName()
    {
        var free = Store.AddSession(Clients.FreeSessions, Clients.FreeSessions.Environments[0], "Libre");
        Store.SetArchived(Store.AddSession(Site.FreeSessions, Site.FreeSessions.Environments[0], "Rangée"), true);
        Store.Rename(Clients, "Clients 2027");

        // Rien de nouveau dans les fichiers : le projet caché n'est pas enregistré, la session garde ses deux identifiants.
        Assert.DoesNotContain("free", File.ReadAllText(Paths.WorkspaceFile));
        var sessionsJson = File.ReadAllText(Paths.SessionsFile);
        Assert.Contains($"\"version\": {SessionCatalog.CurrentVersion}", sessionsJson);
        Assert.Contains($"\"project_id\": \"{Clients.Id}\"", sessionsJson);
        Assert.Contains($"\"environment_id\": \"{Clients.Id}\"", sessionsJson);

        var reloaded = new WorkspaceStore(Paths);
        var group = reloaded.Workspace.Groups.Single();
        var environment = reloaded.Workspace.FindEnvironment(free.EnvironmentId, out var project);
        Assert.Same(group.FreeSessions, project);
        Assert.Equal(("Clients 2027", "Clients 2027", Paths.GroupSessionsDirectory(group.Id)),
            (project!.Name, environment!.Name, project.Folder));
        Assert.Equal("Clients 2027 / Libre", reloaded.Workspace.PathOf(reloaded.Sessions[0]));
        var archived = reloaded.ArchivedSessions().Single();
        Assert.Equal(("Rangée", "Site"), (archived.Session.Name, archived.Project.Name));
        // Les listes de filtres et de projets ne montrent pas les projets cachés.
        Assert.Equal([Ligne.Id], reloaded.Workspace.AllProjects().Select(p => p.Id));
    }

    [Fact]
    public void Drop_MovesSessionsBetweenProjectsAndGroups()
    {
        var inProject = Store.AddSession(Ligne, Ligne.Environments[0], "Projet");
        var free = Store.AddSession(Clients.FreeSessions, Clients.FreeSessions.Environments[0], "Libre");
        Sidebar.Rebuild();
        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);

        Sidebar.Drop(Node(inProject), Node(Site));
        Sidebar.Drop(Node(free), Node(Ligne));
        Sidebar.Drop(Node(free), Node(Site));

        Assert.Equal(
            [(inProject, Site.FreeSessions, Site.Id), (free, Ligne, Ligne.Environments[0].Id), (free, Site.FreeSessions, Site.Id)],
            Moves.Select(m => (m.Session, m.Project, m.Environment.Id)));
        Assert.Equal("Move the session \"Projet\" to the folder \"Site\"?", Dialogs.Questions[0].Split(Environment.NewLine)[0]);
        Assert.StartsWith("Move the session \"Libre\" to the project \"Ligne\"", Dialogs.Questions[1]);
        // Déposée sur son propre groupe ou dans une autre place que "dedans" : refusé.
        Assert.False(Sidebar.CanDrop(Node(free), Node(Clients)));
        Assert.False(Sidebar.CanDrop(Node(inProject), Node(Site), DropPlacement.Before));
    }

    [Fact]
    public void DeleteGroup_RemovesFreeSessions_AndOffersTheirFolders()
    {
        var outer = Store.AddSession(Clients.FreeSessions, Clients.FreeSessions.Environments[0], "Dehors");
        var inner = Store.AddSession(Site.FreeSessions, Site.FreeSessions.Environments[0], "Dedans");
        var other = Store.AddGroup(null, "Autre");
        var kept = Store.AddSession(other.FreeSessions, other.FreeSessions.Environments[0], "Gardée");
        foreach (var session in new[] { outer, inner, kept })
            Store.GetLaunchInfo(session);
        Sidebar.Rebuild();
        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);

        Run(Clients, "Delete");

        Assert.Contains("2 session(s) will be removed from the list.", Dialogs.Questions[0]);
        Assert.Equal([kept], Store.Sessions);
        string[] expected = [Path.Combine(_temp.Path, "Ligne"), Paths.GroupSessionsDirectory(Clients.Id), Paths.GroupSessionsDirectory(Site.Id)];
        Assert.Equal(expected.Order(), RecycleBin.Received.Order());
        Assert.Contains($"- {Paths.GroupSessionsDirectory(Site.Id)}", Dialogs.Questions[1]);
    }

    [Fact]
    public void GroupMenu_OpensTheSessionsFolder_AndItsClaudeFile()
    {
        Run(Clients, "Open the sessions folder");
        Run(Clients, "Folder CLAUDE.md");

        var folder = Paths.GroupSessionsDirectory(Clients.Id);
        var claudeFile = Path.Combine(folder, "CLAUDE.md");
        Assert.Equal([folder, claudeFile], Opened);
        Assert.Equal("", File.ReadAllText(claudeFile));
        File.WriteAllText(claudeFile, "# Consignes du groupe");
        Run(Clients, "Folder CLAUDE.md");
        Assert.Equal("# Consignes du groupe", File.ReadAllText(claudeFile));
        Assert.Equal(
            ["New session", "Open the sessions folder", "Folder CLAUDE.md", "New folder", "New project"],
            Node(Clients).MainActions.Select(a => a.Header));
    }
}
