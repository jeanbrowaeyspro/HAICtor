using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Corbeille factice : note les dossiers reçus, échoue pour ceux qu'on lui désigne. Ne touche jamais au disque.</summary>
internal sealed class FakeRecycleBin : IRecycleBin
{
    public List<string> Received { get; } = [];

    public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void SendToRecycleBin(string folder)
    {
        if (Failing.Contains(folder))
            throw new IOException("Le dossier est ouvert dans un autre programme.");
        Received.Add(folder);
    }
}

/// <summary>Suppression d'un projet ou d'un groupe : question sur ses dossiers du disque et cas où elle n'est jamais posée.</summary>
public sealed class FolderDeletionTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public FolderDeletionTests()
    {
        Store = new WorkspaceStore(new AppPaths(Path.Combine(_temp.Path, "haictor")));
        Profile = Folder("Profil");
        Sidebar = new SidebarViewModel(Store, new AppSettings(), Dialogs, RecycleBin, new FolderDeletion([Profile]));
    }

    private WorkspaceStore Store { get; }
    private ScriptedDialogs Dialogs { get; } = new();
    private FakeRecycleBin RecycleBin { get; } = new();
    private SidebarViewModel Sidebar { get; }

    /// <summary>Dossier protégé, comme le dossier de l'utilisateur.</summary>
    private string Profile { get; }

    public void Dispose()
    {
        Sidebar.Dispose();
        _temp.Dispose();
    }

    private string Folder(string relative)
    {
        var folder = Path.Combine(_temp.Path, relative);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private void Delete(WorkspaceItem item)
    {
        Sidebar.Rebuild();
        Sidebar.AllNodes().First(n => n.Item == item).Actions.Single(a => a.Header == "Delete").Command.Execute(null);
    }

    [Fact]
    public void Project_SecondQuestion_DefaultsToNo_AndSendsToRecycleBinOnlyOnYes()
    {
        var kept = Store.AddProject(null, "Gardé", Folder("Garde"));
        var removed = Store.AddProject(null, "Jeté", Folder("Jete") + "\\");

        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(false);
        Delete(kept);

        Assert.DoesNotContain(kept, Store.Workspace.Projects);
        Assert.Empty(RecycleBin.Received);
        Assert.Contains("You will then be asked whether to also delete its folder from the disk.", Dialogs.Questions[0]);
        Assert.DoesNotContain("The files on disk are not deleted.", Dialogs.Questions[0]);
        Assert.Contains($"Also delete the folder {Path.Combine(_temp.Path, "Garde")} from the disk?", Dialogs.Questions[1]);
        Assert.Contains("Recycle Bin", Dialogs.Questions[1]);

        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);
        Delete(removed);

        Assert.Equal([Path.Combine(_temp.Path, "Jete")], RecycleBin.Received);
        Assert.Empty(Dialogs.Errors);
        Assert.Empty(Dialogs.Answers);
    }

    [Fact]
    public void Project_NoDiskQuestion_ForProtectedMissingOrSharedFolders()
    {
        var parent = Folder("Parent");
        var withParent = Store.AddProject(null, "Parent", parent);
        Store.AddProject(null, "Enfant", Folder(Path.Combine("Parent", "Enfant")));
        var protectedProject = Store.AddProject(null, "Profil", Profile);
        var containsProfile = Store.AddProject(null, "Tout", _temp.Path);
        var missing = Store.AddProject(null, "Absent", Path.Combine(_temp.Path, "Absent"));

        // Une seule réponse par suppression : une deuxième question viderait la file et ferait échouer le test.
        foreach (var project in new[] { withParent, protectedProject, containsProfile, missing })
        {
            Dialogs.Answers.Enqueue(true);
            Delete(project);
            Assert.Contains("The files on disk are not deleted.", Dialogs.Questions[^1]);
        }

        Assert.Equal(4, Dialogs.Questions.Count);
        Assert.Empty(RecycleBin.Received);
        Assert.True(Directory.Exists(Profile));
    }

    [Fact]
    public void Group_ListsFoldersOfAllItsProjects_SubGroupsIncluded_AndKeptOnes()
    {
        var group = Store.AddGroup(null, "Client");
        var sub = Store.AddGroup(group, "Site");
        Store.AddProject(group, "Chariot", Folder("Chariot"));
        Store.AddProject(sub, "Machine", Folder("Machine"));
        Store.AddProject(sub, "Machine détail", Folder(Path.Combine("Machine", "Detail")));
        Store.AddProject(group, "Profil", Profile);
        var outside = Store.AddProject(null, "Hors groupe", Folder(Path.Combine("Partage", "Reste")));
        Store.AddProject(group, "Partagé", Path.Combine(_temp.Path, "Partage"));
        var environment = Store.AddEnvironment(outside, "Autre", []);

        // Environnement : jamais de question sur le disque.
        Dialogs.Answers.Enqueue(true);
        Delete(environment);
        Assert.Contains("The files on disk are not deleted.", Dialogs.Questions[^1]);

        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);
        Delete(group);

        Assert.Contains("You will then be asked whether to also delete the folders of its projects from the disk.", Dialogs.Questions[1]);
        var question = Dialogs.Questions[2];
        Assert.Contains("Also delete the folders of its projects from the disk?", question);
        Assert.Contains("- " + Path.Combine(_temp.Path, "Chariot"), question);
        Assert.Contains("These folders stay on the disk:", question);
        Assert.Contains("- " + Profile, question);
        Assert.Contains("- " + Path.Combine(_temp.Path, "Partage"), question);
        Assert.Equal([Path.Combine(_temp.Path, "Chariot"), Path.Combine(_temp.Path, "Machine")], RecycleBin.Received);
        Assert.Equal([outside], Store.Workspace.AllProjects());
        Assert.Empty(Dialogs.Answers);
    }

    [Fact]
    public void Group_FolderSharedWithDuplicateProject_IsProposed_AndDuplicateListed()
    {
        // Cas de "Non classées" : le même dossier est aussi celui d'un projet rangé ailleurs.
        var unclassified = Store.AddGroup(null, "Non classées");
        Store.AddProject(unclassified, "Outil", Folder("Outil"));
        var group = Store.AddGroup(null, "Outils");
        Store.AddProject(group, "Outil", Path.Combine(_temp.Path, "Outil").ToUpperInvariant());

        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);
        Delete(group);

        Assert.Contains("You will then be asked whether to also delete the folders of its projects from the disk.", Dialogs.Questions[0]);
        Assert.Contains("These projects use the same folder and stay in the list:", Dialogs.Questions[1]);
        Assert.Contains("- Non classées / Outil", Dialogs.Questions[1]);
        Assert.Single(RecycleBin.Received);
    }

    [Fact]
    public void Failure_IsReported_AndProjectStaysRemoved()
    {
        var project = Store.AddProject(null, "Ouvert", Folder("Ouvert"));
        RecycleBin.Failing.Add(Path.Combine(_temp.Path, "Ouvert"));

        Dialogs.Answers.Enqueue(true);
        Dialogs.Answers.Enqueue(true);
        Delete(project);

        Assert.Empty(Store.Workspace.AllProjects());
        var error = Assert.Single(Dialogs.Errors);
        Assert.Contains(Path.Combine(_temp.Path, "Ouvert") + ": Le dossier est ouvert dans un autre programme.", error);
        Assert.Contains("The project stays removed from the list.", error);
    }

    [Fact]
    public void Session_NoDiskQuestion()
    {
        var project = Store.AddProject(null, "Outil", Folder("Outil"));
        var session = Store.AddSession(project, project.Environments.Single(), "S1");

        Dialogs.Answers.Enqueue(true);
        Delete(session);

        Assert.Single(Dialogs.Questions);
        Assert.DoesNotContain("disk", Dialogs.Questions[0]);
        Assert.Empty(Store.Sessions);
    }

    [Fact]
    public void Choose_KeepsRootsProtectedAndSharedFolders_IgnoresMissing_AndMergesNested()
    {
        var policy = new FolderDeletion([@"C:\Users\Jean"], _ => true);

        var choice = policy.Choose(
            [@"C:\", @"D:\", @"C:\Users", @"C:\Users\Jean", @"C:\Users\Jean\Projet", @"C:\Users\Jean\Projet\Sous",
             @"C:\Commun", @"c:\users\jean\projet\", @"C:\Seul", @"C:\Double"],
            [@"C:\Commun\Reste", @"c:\double\"]);

        Assert.Equal([@"C:\Users\Jean\Projet", @"C:\Seul", @"C:\Double"], choice.Proposed);
        Assert.Equal([@"C:\", @"D:\", @"C:\Users", @"C:\Users\Jean", @"C:\Commun"], choice.Kept);

        var missing = new FolderDeletion([], _ => false).Choose([@"C:\Absent"], []);
        Assert.Empty(missing.Proposed);
        Assert.Empty(missing.Kept);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal([FolderPath.Normalize(userProfile)], new FolderDeletion().Choose([userProfile], []).Kept);
    }
}
