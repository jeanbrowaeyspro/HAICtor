using HAICtor.Core.Settings;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Changement de dossier d'un projet, déplacement d'un environnement, dossier de stockage de Claude Code.</summary>
public sealed class FolderChangeTests
{
    private static Session Started(WorkspaceStore store, Project project, EnvironmentProfile environment, string name)
    {
        var session = store.AddSession(project, environment, name);
        store.SetState(session, SessionState.Running);
        store.SetState(session, SessionState.Ended);
        return session;
    }

    [Fact]
    public void ChangeFolder_StartedSessionsWaitInOldFolder_NewSessionsUseNewOne()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "Machine", @"C:\Ancien");
        var environment = project.Environments[0];
        var started = Started(store, project, environment, "Lancée");
        var fresh = store.AddSession(project, environment, "Jamais lancée");

        store.ChangeFolder(project, @"C:\Nouveau");

        Assert.Equal(@"C:\Nouveau", project.Folder);
        Assert.Equal(@"C:\Ancien", started.PendingMoveFrom);
        Assert.Null(fresh.PendingMoveFrom);
        Assert.Equal(@"C:\Ancien", store.GetLaunchInfo(started).WorkingDirectory);
        Assert.Equal(@"C:\Nouveau", store.GetLaunchInfo(fresh).WorkingDirectory);

        var reloaded = new WorkspaceStore(paths);
        Assert.Equal(@"C:\Ancien", Assert.Single(reloaded.PendingMoves()).PendingMoveFrom);
        Assert.Equal(@"C:\Nouveau", Assert.Single(reloaded.Workspace.AllProjects()).Folder);
    }

    [Fact]
    public void ChangeFolder_Twice_KeepsOriginalFolder_AndBackToItClearsMove()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Machine", @"C:\A");
        var session = Started(store, project, project.Environments[0], "S");

        store.ChangeFolder(project, @"C:\B");
        store.ChangeFolder(project, @"C:\C");
        Assert.Equal(@"C:\A", session.PendingMoveFrom);

        store.ChangeFolder(project, @"C:\A\");
        Assert.Null(session.PendingMoveFrom);
    }

    [Fact]
    public void CompleteMove_ClearsPendingMove_AndRaisesSessionMoved()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Machine", @"C:\A");
        var session = Started(store, project, project.Environments[0], "S");
        store.ChangeFolder(project, @"C:\B");
        Session? moved = null;
        store.SessionMoved += (_, s) => moved = s;

        store.CompleteMove(session);

        Assert.Null(session.PendingMoveFrom);
        Assert.Same(session, moved);
        Assert.Equal(@"C:\B", store.GetLaunchInfo(session).WorkingDirectory);
    }

    [Fact]
    public void MoveEnvironment_TakesSessionsAndOptions_ToEndOfTargetProject()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var source = store.AddProject(null, "Source", @"C:\Source");
        var moving = store.AddEnvironment(source, "Essai", new() { ["MODE"] = "essai" });
        var options = new SessionOptions { Model = "opus" };
        store.SetEnvironmentOptions(moving, options);
        var target = store.AddProject(null, "Cible", @"C:\Cible");
        var started = Started(store, source, moving, "Lancée");
        var archived = Started(store, source, moving, "Archivée");
        store.SetArchived(archived, true);
        var stays = Started(store, source, source.Environments[0], "Reste");

        Assert.True(store.CanMoveEnvironment(moving));
        Assert.Equal([target], store.EnvironmentTargets(moving));
        store.MoveEnvironment(moving, target);

        Assert.DoesNotContain(moving, source.Environments);
        Assert.Same(moving, target.Environments[^1]);
        Assert.Same(options, moving.LaunchOptions);
        Assert.Equal("essai", moving.Variables["MODE"]);
        Assert.All(new[] { started, archived }, s =>
        {
            Assert.Equal(target.Id, s.ProjectId);
            Assert.Equal(@"C:\Source", s.PendingMoveFrom);
        });
        Assert.Equal(source.Id, stays.ProjectId);
        Assert.Null(stays.PendingMoveFrom);
    }

    [Fact]
    public void MoveEnvironment_SameFolder_NothingPending_AndOnlyEnvironmentRefused()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var source = store.AddProject(null, "Source", @"C:\Même");
        var moving = store.AddEnvironment(source, "Essai", []);
        var target = store.AddProject(null, "Cible", @"C:\Même");
        var session = Started(store, source, moving, "S");

        store.MoveEnvironment(moving, target);

        Assert.Null(session.PendingMoveFrom);
        Assert.False(store.CanMoveEnvironment(source.Environments[0]));
        Assert.Throws<InvalidOperationException>(() => store.MoveEnvironment(source.Environments[0], target));
    }

    [Fact]
    public void SetEnvironmentOptions_Null_BackToGeneralSetting()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths) { DefaultLaunchOptions = () => new SessionOptions { Effort = "high" } };
        var environment = store.AddProject(null, "P", @"C:\P").Environments[0];

        store.SetEnvironmentOptions(environment, new SessionOptions { Model = "sonnet" });
        Assert.Equal("sonnet", new WorkspaceStore(paths).Workspace.AllProjects().Single().Environments[0].LaunchOptions!.Model);

        store.SetEnvironmentOptions(environment, null);
        Assert.Equal("high", store.LaunchOptionsOf(environment).Effort);
        Assert.Null(new WorkspaceStore(paths).Workspace.AllProjects().Single().Environments[0].LaunchOptions);
    }

    [Fact]
    public void StorageFolderMover_MovesAndMerges_NeverOverwrites_KeepsWaitingSessions()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "projects");
        var source = TranscriptLocator.StorageFolder(root, @"C:\Ancien");
        var target = TranscriptLocator.StorageFolder(root, @"C:\Nouveau");
        var moved = Guid.NewGuid();
        var waiting = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(source, moved.ToString("D"), "subagents"));
        File.WriteAllText(Path.Combine(source, TranscriptLocator.FileName(moved)), "historique");
        File.WriteAllText(Path.Combine(source, moved.ToString("D"), "subagents", "a.jsonl"), "agent");
        File.WriteAllText(Path.Combine(source, TranscriptLocator.FileName(waiting)), "en cours");
        Directory.CreateDirectory(Path.Combine(source, "memory"));
        File.WriteAllText(Path.Combine(source, "memory", "MEMORY.md"), "ancienne");
        File.WriteAllText(Path.Combine(source, "memory", "projet.md"), "fait");
        Directory.CreateDirectory(Path.Combine(target, "memory"));
        File.WriteAllText(Path.Combine(target, "memory", "MEMORY.md"), "nouvelle");

        var left = StorageFolderMover.Move(root, @"C:\Ancien", root, @"C:\Nouveau", [waiting]);

        Assert.Equal([Path.Combine(source, "memory", "MEMORY.md")], left);
        Assert.Equal("historique", File.ReadAllText(Path.Combine(target, TranscriptLocator.FileName(moved))));
        Assert.Equal("agent", File.ReadAllText(Path.Combine(target, moved.ToString("D"), "subagents", "a.jsonl")));
        Assert.Equal("fait", File.ReadAllText(Path.Combine(target, "memory", "projet.md")));
        Assert.Equal("nouvelle", File.ReadAllText(Path.Combine(target, "memory", "MEMORY.md")));
        Assert.Equal("ancienne", File.ReadAllText(Path.Combine(source, "memory", "MEMORY.md")));
        Assert.True(File.Exists(Path.Combine(source, TranscriptLocator.FileName(waiting))));
        Assert.False(File.Exists(Path.Combine(target, TranscriptLocator.FileName(waiting))));
    }

    [Fact]
    public void StorageFolderMover_EmptySourceRemoved_SameFolderIgnored()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "projects");
        var source = TranscriptLocator.StorageFolder(root, @"C:\Ancien");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "x.jsonl"), "x");

        Assert.Empty(StorageFolderMover.Move(root, @"C:\Ancien", root, @"C:\Ancien", []));
        Assert.True(File.Exists(Path.Combine(source, "x.jsonl")));

        Assert.Empty(StorageFolderMover.Move(root, @"C:\Ancien", root, @"C:\Nouveau", []));
        Assert.False(Directory.Exists(source));
    }

    private static TreeNode Node(SidebarViewModel sidebar, WorkspaceItem item) => sidebar.AllNodes().Single(n => n.Item == item);

    [Fact]
    public void MoveTo_OffersSamePlacesAsDragAndDrop()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var a = store.AddGroup(null, "A");
        var b = store.AddGroup(a, "B");
        store.UnclassifiedGroup("Non classées");
        var project = store.AddProject(null, "Machine", @"C:\Machine");
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(store, new AppSettings(), dialogs);

        // Groupe de premier niveau : ni lui-même, ni ses sous-groupes, ni "Non classées" : nulle part où aller.
        Assert.Null(Node(sidebar, a).MoveToAction);
        Assert.Null(Node(sidebar, store.UnclassifiedGroup("Non classées")).RenameAction);
        Assert.NotNull(Node(sidebar, a).RenameAction);

        // Projet : emplacement actuel présélectionné, rangé dans le groupe choisi et toujours sélectionné.
        dialogs.Answers.Enqueue(2);
        Node(sidebar, project).MoveToAction!.Command.Execute(null);
        var (places, selected) = Assert.Single(dialogs.PlaceChoices);
        Assert.Equal(["(top level)", "A", "A / B", "Non classées"], places);
        Assert.Equal(0, selected);
        Assert.Contains(project, b.Projects);
        Assert.Equal(project, sidebar.SelectedNode?.Item);

        // Même emplacement que l'actuel : rien ne change.
        dialogs.Answers.Enqueue(2);
        Node(sidebar, project).MoveToAction!.Command.Execute(null);
        Assert.Equal(2, dialogs.PlaceChoices[^1].Selected);
        Assert.Contains(project, b.Projects);
    }

    [Fact]
    public void ChangeFolder_SameFolderOrRefusedMerge_ChangesNothing()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var old = Directory.CreateDirectory(Path.Combine(temp.Path, "ancien")).FullName;
        var project = store.AddProject(null, "Machine", old);
        var other = store.AddProject(null, "Chariot", @"C:\Chariot");
        var running = store.AddSession(project, project.Environments[0], "En cours");
        store.SetState(running, SessionState.Running);
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(store, new AppSettings(), dialogs);
        FolderChange? requested = null;
        sidebar.ProjectFolderChangeRequested += (_, change) => requested = change;
        var action = Node(sidebar, project).ChangeFolderAction!;
        Assert.Null(Node(sidebar, other).MoveToAction);

        dialogs.Answers.Enqueue(old + @"\");
        action.Command.Execute(null);
        Assert.Empty(dialogs.Questions);

        // Dossier d'un autre projet : question Oui / Non, Non garde tout.
        dialogs.Answers.Enqueue(@"C:\Chariot");
        dialogs.Answers.Enqueue(false);
        action.Command.Execute(null);
        Assert.Contains("Chariot", Assert.Single(dialogs.Questions));
        Assert.Null(requested);

        // Oui, puis confirmation qui cite les dossiers et la session en cours.
        dialogs.Answers.Enqueue(@"C:\Chariot");
        dialogs.Answers.Enqueue(true);
        dialogs.Answers.Enqueue(true);
        action.Command.Execute(null);
        var confirmation = dialogs.Questions[^1];
        Assert.Contains(old, confirmation);
        Assert.Contains(@"C:\Chariot", confirmation);
        Assert.Contains("En cours", confirmation);
        Assert.Contains("as soon as the agent pauses", confirmation);
        Assert.Equal(new FolderChange(project, @"C:\Chariot"), requested);
    }

    [Fact]
    public void MoveEnvironment_OnlyFromProjectWithSeveralEnvironments()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Machine", @"C:\Machine");
        var second = store.AddEnvironment(project, "Bedrock", []);
        var target = store.AddProject(null, "Chariot", @"C:\Machine");
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(store, new AppSettings(), dialogs);

        // Même dossier : pas de confirmation, l'environnement passe dans l'autre projet.
        dialogs.Answers.Enqueue(0);
        Node(sidebar, second).MoveToAction!.Command.Execute(null);
        Assert.Equal(["Chariot"], dialogs.PlaceChoices[^1].Places);
        Assert.Empty(dialogs.Questions);
        Assert.Same(second, target.Environments[^1]);
        Assert.Single(project.Environments);
    }
}
