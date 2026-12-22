using HAICtor.Core.Diff;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

public sealed class ItemDetailsTests
{
    private static DetailField Field(DetailSection section, string label) => section.Fields.Single(f => f.Label == label);

    /// <summary>Ce que montre la ligne : le choix de sa liste, sinon sa valeur, sinon ses liens.</summary>
    private static string Value(DetailSection section, string label) => Field(section, label) switch
    {
        { Choice: { } choice } => choice.Options[choice.SelectedIndex],
        { Value: "" } field => string.Join(", ", field.Links.Select(l => l.Header)),
        var field => field.Value,
    };

    [Fact]
    public void ProjectCard_ShowsFolderEnvironmentAndSessions_AndGoesAwayForASession()
    {
        using var temp = new TempDirectory();
        var folder = Path.Combine(temp.Path, "Scierie");
        Directory.CreateDirectory(Path.Combine(folder, ".git"));
        File.WriteAllText(Path.Combine(folder, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(folder, "CLAUDE.md"), "# Consignes");
        var store = new WorkspaceStore(new AppPaths(Path.Combine(temp.Path, "app")));
        var group = store.AddGroup(null, "Clients");
        var project = store.AddProject(group, "Scierie", folder);
        var environment = project.Environments.Single();
        environment.LaunchOptions = new SessionOptions { PermissionMode = PermissionMode.AcceptEdits, Model = "opus", Effort = "xhigh" };
        var first = store.AddSession(project, environment, "Réglage axes");
        var latest = store.AddSession(project, environment, "Revue IHM");
        latest.LastActiveAt = first.LastActiveAt.AddHours(1);
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());

        sidebar.Select(project.Id);
        sidebar.UpdateSessionState(first, SessionState.Running);
        var details = sidebar.Details!;
        Assert.Equal(NodeKind.Project, details.Kind);
        Assert.Equal("Scierie", details.Title);
        Assert.Equal("Clients / Scierie", details.Path);
        Assert.Equal(folder, details.Folder);
        Assert.True(details.FolderExists);

        var projectSection = details.Sections[0];
        Assert.Equal(folder, Value(projectSection, "Project folder"));
        Assert.Equal("CLAUDE.md", Value(projectSection, "Instruction files"));
        Assert.Equal("main", Value(projectSection, "Git branch"));
        Assert.Equal("2 (1 running)", Value(projectSection, "Sessions"));
        Assert.StartsWith("Revue IHM · ", Value(projectSection, "Latest session"));

        var environmentSection = details.Sections[1];
        Assert.Equal("Environment: Scierie", environmentSection.Title);
        Assert.Equal("Accept edits", Value(environmentSection, "Permission mode"));
        Assert.Equal(ModelCatalog.ClaudeName("opus"), Value(environmentSection, "Model"));
        Assert.Equal("Extra high", Value(environmentSection, "Effort"));
        Assert.Equal("No variable", Value(environmentSection, "Variables"));
        Assert.Empty(environmentSection.Actions);

        // Boutons de la fiche : les actions du menu de l'arborescence, sans Renommer ni Supprimer.
        var node = Assert.IsType<ProjectNode>(sidebar.SelectedNode);
        Assert.Equal(["New session", "Edit environment", "New environment"], details.Actions.Select(a => a.Header));
        Assert.All(details.Actions, action => Assert.Contains(action, node.Actions));

        // Nouvelle session depuis la fiche : la session est sélectionnée, la fiche laisse la place à son terminal.
        details.Actions[0].Command.Execute(null);
        Assert.IsType<SessionNode>(sidebar.SelectedNode);
        Assert.Null(sidebar.Details);
    }

    [Fact]
    public void GroupAndEnvironmentCards_ListContentsAndEnvironmentActions()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var group = store.AddGroup(null, "Clients");
        store.AddGroup(group, "Archives");
        var project = store.AddProject(group, "Scierie", Path.Combine(temp.Path, "absent"));
        var local = store.AddEnvironment(project, "Local", new Dictionary<string, string> { ["MODE"] = "essai" });
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());

        sidebar.Select(group.Id);
        var groupCard = sidebar.Details!;
        Assert.Null(groupCard.Folder);
        Assert.Equal(["New session", "Open the sessions folder", "Folder CLAUDE.md", "New folder", "New project"], groupCard.Actions.Select(a => a.Header));
        Assert.Equal(["Folder", "Scierie", "Sessions"], groupCard.Sections.Single().Fields.Select(f => f.Label));
        Assert.Equal("No session", Value(groupCard.Sections[0], "Sessions"));

        // Projet à deux environnements : une rubrique par environnement, avec ses propres boutons.
        sidebar.Select(project.Id);
        var projectCard = sidebar.Details!;
        Assert.False(projectCard.FolderExists);
        Assert.EndsWith("(folder not found)", Value(projectCard.Sections[0], "Project folder"));
        Assert.Equal(["New environment"], projectCard.Actions.Select(a => a.Header));
        Assert.Equal(["New session", "Edit"], projectCard.Sections[2].Actions.Select(a => a.Header));

        sidebar.Select(local.Id);
        var environmentCard = sidebar.Details!;
        Assert.Equal(NodeKind.Environment, environmentCard.Kind);
        Assert.Equal("Clients / Scierie / Local", environmentCard.Path);
        Assert.Equal("MODE=essai", Value(environmentCard.Sections[0], "Variables"));
        Assert.Equal("General setting (Default model)", Value(environmentCard.Sections[0], "Model"));
    }

    [Fact]
    public void Card_EditsLaunchOptions_OpensFiles_AndSelectsLatestSession()
    {
        using var temp = new TempDirectory();
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Scierie")).FullName;
        var store = new WorkspaceStore(new AppPaths(Path.Combine(temp.Path, "app")))
        {
            DefaultLaunchOptions = () => new SessionOptions { Model = "sonnet" },
        };
        var project = store.AddProject(null, "Scierie", folder);
        var environment = project.Environments.Single();
        var session = store.AddSession(project, environment, "Réglage axes");
        using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
        var opened = new List<string>();
        sidebar.OpenRequested += (_, path) => opened.Add(path);
        sidebar.Select(project.Id);
        var details = sidebar.Details!;
        Assert.NotNull(details.RenameAction);
        Assert.NotNull(details.ChangeFolderAction);
        Assert.Null(details.MoveToAction);

        // Réglage général en tête, avec sa valeur. Un choix concret part du réglage général, puis s'ajoute aux autres.
        var section = details.Sections[1];
        var model = Field(section, "Model").Choice!;
        var effort = Field(section, "Effort").Choice!;
        Assert.Equal($"General setting ({ModelCatalog.ClaudeName("sonnet")})", model.Options[0]);
        Assert.Equal(0, model.SelectedIndex);
        effort.SelectedIndex = effort.Options.ToList().IndexOf("High");
        Assert.Equal(new SessionOptions { Model = "sonnet", Effort = "high" }, environment.LaunchOptions);
        Assert.Equal(ModelCatalog.ClaudeName("sonnet"), Value(section, "Model"));
        model.SelectedIndex = model.Options.ToList().IndexOf(ModelCatalog.ClaudeName("opus"));
        Assert.Equal(new SessionOptions { Model = "opus", Effort = "high" }, store.LaunchOptionsOf(environment));

        // "Réglage général" remet tous les réglages de l'environnement à ceux des Paramètres.
        model.SelectedIndex = 0;
        Assert.Null(environment.LaunchOptions);
        Assert.Equal(0, effort.SelectedIndex);

        // Sans fichier d'instructions : "Créer CLAUDE.md" crée le fichier vide et l'ouvre.
        Assert.Equal("No file", Value(details.Sections[0], "Instruction files"));
        Field(details.Sections[0], "Instruction files").Links.Single().Command.Execute(null);
        var file = Path.Combine(folder, "CLAUDE.md");
        Assert.Equal("", File.ReadAllText(file));
        Assert.Equal([file], opened);
        Assert.Equal("CLAUDE.md", Value(sidebar.Details!.Sections[0], "Instruction files"));

        // Dernière session : son lien la sélectionne.
        Field(sidebar.Details!.Sections[0], "Latest session").Links.Single().Command.Execute(null);
        Assert.Same(session, Assert.IsType<SessionNode>(sidebar.SelectedNode).Session);
    }

    [Fact]
    public void GitBranch_IsReadFromHeadOfRepositoryOrWorktree()
    {
        using var temp = new TempDirectory();
        var repository = Path.Combine(temp.Path, "depot");
        var gitDirectory = Path.Combine(repository, ".git");
        Directory.CreateDirectory(Path.Combine(gitDirectory, "worktrees", "fiche"));
        File.WriteAllText(Path.Combine(gitDirectory, "HEAD"), "0123456789abcdef\n");
        File.WriteAllText(Path.Combine(gitDirectory, "worktrees", "fiche", "HEAD"), "ref: refs/heads/agent-fiche\n");
        var worktree = Path.Combine(temp.Path, "fiche");
        Directory.CreateDirectory(Path.Combine(worktree, "src"));
        File.WriteAllText(Path.Combine(worktree, ".git"), $"gitdir: {Path.Combine(gitDirectory, "worktrees", "fiche")}\n");

        Assert.Equal("0123456", GitBranchReader.Read(Path.Combine(repository, "absent", "dossier")));
        Assert.Equal("agent-fiche", GitBranchReader.Read(Path.Combine(worktree, "src")));
        Assert.Null(GitBranchReader.Read(temp.Path));
    }
}
