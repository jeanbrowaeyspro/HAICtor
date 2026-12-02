using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Session demandée sur un dossier par le menu contextuel de l'Explorateur.</summary>
public sealed class SidebarOpenFolderTests
{
    [Fact]
    public void KnownFolder_StartsANewSessionWithoutQuestion()
    {
        using var temp = new TempDirectory();
        var (store, dialogs, sidebar) = Create(temp);
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Affaire")).FullName;
        var project = store.AddProject(null, "Affaire", folder);

        var session = sidebar.OpenFolder(folder.ToUpperInvariant());

        Assert.Equal(project.Environments[0].Id, session!.EnvironmentId);
        Assert.Empty(dialogs.Questions);
        sidebar.Dispose();
    }

    [Fact]
    public void UnknownFolder_CreateTheProject_NamedAndClassifiedUnderNearestProject()
    {
        using var temp = new TempDirectory();
        var (store, dialogs, sidebar) = Create(temp);
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "Affaire")).FullName;
        var group = store.AddGroup(null, "Clients");
        store.AddProject(group, "Affaire", root);
        var folder = Directory.CreateDirectory(Path.Combine(root, "Docs")).FullName;
        dialogs.Answers.Enqueue(0);
        dialogs.Answers.Enqueue("Documentation");

        var session = sidebar.OpenFolder(folder);

        var project = store.ProjectOfFolder(folder)!;
        Assert.Equal("Documentation", project.Name);
        Assert.Same(group, store.Workspace.ParentGroupOf(project));
        Assert.Equal(project.Environments[0].Id, session!.EnvironmentId);
        Assert.Single(dialogs.Questions);
        sidebar.Dispose();
    }

    [Fact]
    public void UnknownFolder_FreeSession_GoesToUnclassified()
    {
        using var temp = new TempDirectory();
        var (store, dialogs, sidebar) = Create(temp);
        var root = Directory.CreateDirectory(Path.Combine(temp.Path, "Affaire")).FullName;
        store.AddProject(store.AddGroup(null, "Clients"), "Affaire", root);
        var folder = Directory.CreateDirectory(Path.Combine(root, "Docs")).FullName;
        dialogs.Answers.Enqueue(1);

        var session = sidebar.OpenFolder(folder);

        var project = store.ProjectOfFolder(folder)!;
        Assert.Equal("Docs", project.Name);
        Assert.True(store.IsInUnclassified(project));
        Assert.NotNull(session);
        sidebar.Dispose();
    }

    [Fact]
    public void UnknownFolder_Cancelled_CreatesNothing()
    {
        using var temp = new TempDirectory();
        var (store, dialogs, sidebar) = Create(temp);
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "Affaire")).FullName;
        dialogs.Answers.Enqueue(null);

        Assert.Null(sidebar.OpenFolder(folder));
        Assert.Null(store.ProjectOfFolder(folder));
        Assert.Empty(store.Sessions);
        sidebar.Dispose();
    }

    [Fact]
    public void MissingFolder_ShowsAnError()
    {
        using var temp = new TempDirectory();
        var (store, dialogs, sidebar) = Create(temp);

        Assert.Null(sidebar.OpenFolder(Path.Combine(temp.Path, "Absent")));
        Assert.Single(dialogs.Errors);
        Assert.Empty(store.Sessions);
        sidebar.Dispose();
    }

    private static (WorkspaceStore Store, ScriptedDialogs Dialogs, SidebarViewModel Sidebar) Create(TempDirectory temp)
    {
        var store = new WorkspaceStore(new AppPaths(Path.Combine(temp.Path, "HAICtor")));
        var dialogs = new ScriptedDialogs();
        return (store, dialogs, new SidebarViewModel(store, new AppSettings(), dialogs));
    }
}
