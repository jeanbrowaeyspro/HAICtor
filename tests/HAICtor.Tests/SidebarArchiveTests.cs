using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Archivage des sessions : rubrique "Archivées", restauration, persistance.</summary>
public sealed class SidebarArchiveTests
{
    private static MenuAction Action(TreeNode node, string header) => node.Actions.Single(a => a.Header == header);

    private static SessionNode TreeSession(SidebarViewModel sidebar, Session session) =>
        sidebar.Nodes.SelectMany(n => n.SelfAndDescendants()).OfType<SessionNode>().Single(n => n.Session == session);

    [Fact]
    public void Unclassified_HidesProjectsAndGroupsWithOnlyArchivedSessions()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var unclassified = store.UnclassifiedGroup("Unclassified");
        var subgroup = store.UnclassifiedSubgroup(unclassified, UnclassifiedKind.Worktree, "Worktrees");
        var archivedOnly = store.AddProject(unclassified, "Ancien", @"C:\Ancien");
        store.SetArchived(store.AddSession(archivedOnly, archivedOnly.Environments[0], "A"), true);
        var worktree = store.AddProject(subgroup, "essai", @"C:\Outil\.claude\worktrees\essai");
        var archived = store.AddSession(worktree, worktree.Environments[0], "B");
        store.SetArchived(archived, true);
        var empty = store.AddProject(unclassified, "Nouveau", @"C:\Nouveau");
        var classified = store.AddProject(null, "Classé", @"C:\Classe");
        store.SetArchived(store.AddSession(classified, classified.Environments[0], "C"), true);

        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());

        Assert.Equal(["Classé", "Unclassified"], sidebar.Nodes.Select(n => n.Name));
        Assert.Equal(["Nouveau"], sidebar.Nodes[1].Children.Select(n => n.Name));
        Assert.Equal(3, sidebar.ArchivedNodes.Count);

        // Restaurée : le projet et son sous-groupe reviennent.
        store.SetArchived(archived, false);
        store.Delete(empty);
        sidebar.Rebuild();
        Assert.Equal(["Worktrees"], sidebar.Nodes[1].Children.Select(n => n.Name));
    }

    [Fact]
    public void Archive_StopsAndHidesSession_RestorePutsItBack_AndBothArePersisted()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var first = store.AddSession(project, project.Environments.Single(), "S1");
        var second = store.AddSession(project, project.Environments.Single(), "S2");
        var settings = new AppSettings();
        using var sidebar = new SidebarViewModel(store, settings, new ScriptedDialogs());
        var stopped = new List<Session>();
        // Comme la zone centrale : l'arrêt est fait tout de suite et la session passe à terminée.
        sidebar.SessionStopRequested += (_, s) =>
        {
            stopped.Add(s);
            sidebar.UpdateSessionState(s, SessionState.Ended);
        };
        sidebar.UpdateSessionState(first, SessionState.Running);
        sidebar.Select(first.Id);
        Assert.False(sidebar.HasArchived);

        Action(TreeSession(sidebar, first), "Archive").Command.Execute(null);

        Assert.Equal([first], stopped);
        Assert.True(first.IsArchived);
        Assert.Equal(SessionState.Ended, first.State);
        var projectNode = Assert.IsType<ProjectNode>(sidebar.SelectedNode);
        Assert.Equal([second], projectNode.Children.OfType<SessionNode>().Select(n => n.Session));
        var archived = Assert.Single(sidebar.ArchivedNodes);
        Assert.Equal((first, "Outil", null), (archived.Session, archived.Detail, archived.Parent));
        Assert.Equal(["Restore", "Delete"], archived.Actions.Select(a => a.Header));
        Assert.True(sidebar.HasArchived);
        Assert.Equal("Archived (1)", sidebar.ArchiveHeader);
        Assert.False(sidebar.IsArchiveExpanded);

        // Relu au démarrage suivant : toujours archivée, rubrique repliée.
        var reloadedStore = new WorkspaceStore(paths);
        using var reloaded = new SidebarViewModel(reloadedStore, settings, new ScriptedDialogs());
        Assert.True(reloadedStore.Sessions.Single(s => s.Id == first.Id).IsArchived);
        Assert.Equal(first.Id, Assert.Single(reloaded.ArchivedNodes).Item.Id);
        Assert.False(reloaded.IsArchiveExpanded);

        // Cliquée : affichée comme une session arrêtée, rubrique dépliée, projet dans le titre.
        Session? shown = null;
        sidebar.SessionSelected += (_, s) => shown = s;
        sidebar.Select(first.Id);
        Assert.Same(archived, sidebar.SelectedNode);
        Assert.Same(first, shown);
        Assert.True(sidebar.IsArchiveExpanded);
        Assert.Equal(("Outil", "Outil"), (sidebar.CurrentProjectName, sidebar.CurrentProjectPath));
        Assert.False(projectNode.IsSelected);

        Action(archived, "Restore").Command.Execute(null);

        Assert.False(first.IsArchived);
        Assert.False(sidebar.HasArchived);
        var restored = Assert.IsType<SessionNode>(sidebar.SelectedNode);
        Assert.Same(first, restored.Session);
        Assert.Contains("Archive", restored.Actions.Select(a => a.Header));
        Assert.False(new WorkspaceStore(paths).Sessions.Single(s => s.Id == first.Id).IsArchived);
    }

    [Fact]
    public void Archive_OfUnselectedSession_KeepsSelection()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var first = store.AddSession(project, project.Environments.Single(), "S1");
        var second = store.AddSession(project, project.Environments.Single(), "S2");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        sidebar.Select(second.Id);

        Action(TreeSession(sidebar, first), "Archive").Command.Execute(null);

        Assert.Same(second, Assert.IsType<SessionNode>(sidebar.SelectedNode).Session);
    }

    [Fact]
    public void ArchivedSession_RestartedFromHistory_ReturnsToTree()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var session = store.AddSession(project, project.Environments.Single(), "S1");
        store.SetArchived(session, true);
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        sidebar.Select(session.Id);

        sidebar.UpdateSessionState(session, SessionState.Running);

        Assert.False(session.IsArchived);
        Assert.Empty(sidebar.ArchivedNodes);
        var node = Assert.IsType<SessionNode>(sidebar.SelectedNode);
        Assert.Same(session, node.Session);
        Assert.Equal("Stop", node.Actions[0].Header);
    }

    [Fact]
    public void ArchivedSession_CanBeDeleted_AndIsLeftOutOfCountsAndDrops()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Outil", @"C:\Outil");
        var environment = project.Environments.Single();
        var other = store.AddEnvironment(project, "Autre", []);
        var kept = store.AddSession(project, environment, "S1");
        var archived = store.AddSession(project, environment, "S2");
        store.SetArchived(archived, true);
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(store, new AppSettings(), dialogs);

        // Projet à deux environnements : le détail de la session archivée donne aussi son environnement.
        var node = Assert.Single(sidebar.ArchivedNodes);
        Assert.Equal($"Outil · {environment.Name}", node.Detail);
        Assert.Equal([kept], store.SessionsOf(environment));
        Assert.Equal([kept], store.SessionsShownInside(project));
        Assert.Equal(2, store.SessionsInside(project).Count);
        var otherNode = sidebar.AllNodes().OfType<EnvironmentNode>().Single(e => e.Environment == other);
        Assert.False(sidebar.CanDrop(node, otherNode));

        dialogs.Answers.Enqueue(true);
        Action(node, "Delete").Command.Execute(null);

        Assert.Equal([kept], store.Sessions);
        Assert.Empty(sidebar.ArchivedNodes);
    }
}
