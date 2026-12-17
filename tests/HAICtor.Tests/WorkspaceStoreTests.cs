using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

public sealed class WorkspaceStoreTests
{
    [Fact]
    public void PathOf_GivesGroupsProjectAndSession()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(store.AddGroup(store.AddGroup(null, "Client"), "Site"), "Machine", @"C:\Travail\Machine");
        var session = store.AddSession(project, Assert.Single(project.Environments), "Réglage");

        Assert.Equal("Client / Site / Machine / Réglage", store.Workspace.PathOf(session));
        Assert.Equal("Client/Site/Machine", store.Workspace.PathOf(project, "/"));
    }

    [Fact]
    public void ImportWorkspace_ReplacesOrganization_KeepsLocalProjectsWithSessions()
    {
        using var source = new TempDirectory();
        var from = new WorkspaceStore(new AppPaths(source.Path));
        var client = from.AddGroup(null, "Client");
        from.AddProject(client, "Machine", @"C:\Travail\Machine");

        using var target = new TempDirectory();
        var to = new WorkspaceStore(new AppPaths(target.Path));
        to.AddProject(null, "Seul", @"C:\Travail\Seul");
        var kept = to.AddProject(null, "Avec session", @"C:\Travail\AvecSession");
        to.AddSession(kept, Assert.Single(kept.Environments), "S1");
        var imported = false;
        to.WorkspaceImported += (_, _) => imported = true;

        Assert.True(to.ImportWorkspace(from.ExportWorkspace()));

        Assert.True(imported);
        Assert.Equal(["Client"], to.Workspace.Groups.Select(g => g.Name));
        Assert.Equal(["Avec session", "Machine"], to.Workspace.AllProjects().Select(p => p.Name));
        Assert.False(to.ImportWorkspace("pas du json"u8.ToArray()));
        Assert.Equal(["Client"], new WorkspaceStore(new AppPaths(target.Path)).Workspace.Groups.Select(g => g.Name));
    }

    [Fact]
    public void Workspace_SentAndReceived_FoldersFollowEachProfile()
    {
        using var source = new TempDirectory();
        var from = new WorkspaceStore(new AppPaths(source.Path, userProfile: @"C:\Users\jeanb"));
        from.AddProject(null, "HAICtor", @"C:\Users\jeanb\Documents\HAICtor");
        from.AddProject(null, "Partagé", @"D:\Affaires\Machine");

        var sent = System.Text.Encoding.UTF8.GetString(from.ExportWorkspace());
        Assert.Contains(@"%USERPROFILE%\\Documents\\HAICtor", sent);
        Assert.DoesNotContain("jeanb", sent);
        Assert.Equal(@"C:\Users\jeanb\Documents\HAICtor", from.Workspace.AllProjects().First().Folder);

        using var target = new TempDirectory();
        var to = new WorkspaceStore(new AppPaths(target.Path, userProfile: @"C:\Users\JeanBrowaeys"));
        Assert.True(to.ImportWorkspace(from.ExportWorkspace()));

        Assert.Equal([@"C:\Users\JeanBrowaeys\Documents\HAICtor", @"D:\Affaires\Machine"], to.Workspace.AllProjects().Select(p => p.Folder));
    }

    [Fact]
    public void Load_FolderOfAnotherProfile_MovedToThisProfile()
    {
        using var temp = new TempDirectory();
        var other = new WorkspaceStore(new AppPaths(temp.Path, userProfile: @"C:\Users\jeanb"));
        other.AddProject(null, "HAICtor", @"C:\Users\jeanb_absent_haictor\Documents\HAICtor");

        var here = new WorkspaceStore(new AppPaths(temp.Path, userProfile: @"C:\Users\JeanBrowaeys"));

        Assert.Equal(@"C:\Users\JeanBrowaeys\Documents\HAICtor", Assert.Single(here.Workspace.AllProjects()).Folder);
        Assert.Equal(@"C:\Users\JeanBrowaeys\Documents\HAICtor",
            Assert.Single(new WorkspaceStore(new AppPaths(temp.Path, userProfile: @"C:\Users\JeanBrowaeys")).Workspace.AllProjects()).Folder);
    }

    [Theory]
    [InlineData(@"C:\Users\Public\Documents", @"C:\Users\Public\Documents")]
    [InlineData(@"C:\Users\JeanBrowaeys\Docs", @"C:\Users\JeanBrowaeys\Docs")]
    [InlineData(@"C:\Users\jeanb\Docs", @"C:\Users\JeanBrowaeys\Docs")]
    [InlineData(@"%USERPROFILE%\Docs", @"C:\Users\JeanBrowaeys\Docs")]
    [InlineData(@"D:\Users\jeanb", @"C:\Users\JeanBrowaeys")]
    [InlineData(@"\\serveur\Users\jeanb", @"\\serveur\Users\jeanb")]
    public void ProfilePaths_Local(string path, string expected) =>
        Assert.Equal(expected, ProfilePaths.Local(path, @"C:\Users\JeanBrowaeys", p => p.Contains("Public")));

    [Fact]
    public void Store_RoundTrip_KeepsHierarchyAndResetsSessionState()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var client = store.AddGroup(null, "Client");
        var site = store.AddGroup(client, "Site");
        var project = store.AddProject(site, "Machine", @"C:\Travail\Machine");
        var environment = Assert.Single(project.Environments);
        store.UpdateEnvironment(environment, "Local", new() { ["MODE"] = "essai" });
        var session = store.AddSession(project, environment, "Première");
        store.SetState(session, SessionState.Running);

        var reloaded = new WorkspaceStore(paths);

        var reloadedProject = Assert.Single(reloaded.Workspace.AllProjects());
        Assert.Equal(@"C:\Travail\Machine", reloadedProject.Folder);
        Assert.Equal("Site", reloaded.Workspace.ParentGroupOf(reloadedProject)!.Name);
        Assert.Equal("essai", reloadedProject.Environments[0].Variables["MODE"]);
        var reloadedSession = Assert.Single(reloaded.Sessions);
        Assert.Equal(SessionState.Ended, reloadedSession.State);
        Assert.True(reloadedSession.RemoteControl);
        Assert.Equal(session.ClaudeSessionId, reloadedSession.ClaudeSessionId);

        var json = File.ReadAllText(paths.WorkspaceFile);
        Assert.Contains("\n  \"groups\": [", json.Replace("\r", ""));
        Assert.Contains("\"kind\": \"local\"", json);
        Assert.Contains("\"remote_control\": true", File.ReadAllText(paths.SessionsFile));
    }

    [Fact]
    public void Project_AlwaysHasAnEnvironment_NamedAfterIt()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "Atelier", @"C:\Travail\Atelier");
        var environment = Assert.Single(project.Environments);
        Assert.Equal(("Atelier", EnvironmentKind.Local), (environment.Name, environment.Kind));

        // Le renommage du projet est suivi par l'environnement qui porte son nom, pas par un environnement renommé.
        store.Rename(project, "Atelier 2");
        Assert.Equal("Atelier 2", environment.Name);
        store.UpdateEnvironment(environment, "Atelier", []);
        store.Rename(project, "Atelier 3");
        Assert.Equal("Atelier", environment.Name);

        // Projet enregistré sans environnement (version antérieure) : il en reçoit un au chargement, enregistré.
        project.Environments.Clear();
        store.Save();
        Assert.Equal("Atelier 3", Assert.Single(Assert.Single(new WorkspaceStore(paths).Workspace.Projects).Environments).Name);
        Assert.Contains("\"kind\": \"local\"", File.ReadAllText(paths.WorkspaceFile));
    }

    [Fact]
    public void LaunchOptions_AreRememberedPerEnvironment()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var local = project.Environments.Single();
        var other = store.AddEnvironment(project, "Autre", []);
        var session = store.AddSession(project, local, "Première");
        var otherSession = store.AddSession(project, other, "Seconde");
        Assert.Equal(new SessionOptions(), store.GetLaunchInfo(session).Options);

        var chosen = new SessionOptions { PermissionMode = PermissionMode.AcceptEdits, Model = "opus[1m]", Effort = "high" };
        store.SetLaunchOptions(session, chosen);

        var reloaded = new WorkspaceStore(paths);
        Assert.Equal(chosen, reloaded.GetLaunchInfo(reloaded.Sessions.Single(s => s.Id == session.Id)).Options);
        Assert.Equal(new SessionOptions(), reloaded.GetLaunchInfo(reloaded.Sessions.Single(s => s.Id == otherSession.Id)).Options);
        Assert.Contains("\"permission_mode\": \"accept_edits\"", File.ReadAllText(paths.WorkspaceFile));
    }

    [Fact]
    public void LaunchOptions_SessionThenEnvironmentThenGeneralSetting()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var general = new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "opus", Effort = "high" };
        var store = new WorkspaceStore(paths) { DefaultLaunchOptions = () => general };
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var local = project.Environments.Single();
        var other = store.AddEnvironment(project, "Autre", []);

        // Environnement sans choix propre : réglage général.
        var first = store.AddSession(project, local, "Première");
        Assert.Equal(general, store.GetLaunchInfo(first).Options);
        Assert.Equal(general, store.LaunchOptionsOf(local));

        // Choix fait dans la barre d'une session : retenu par la session et par son environnement, qui passe avant le général.
        var chosen = new SessionOptions { PermissionMode = PermissionMode.Plan, Model = "sonnet", Effort = "low" };
        store.SetLaunchOptions(first, chosen);
        Assert.Equal(chosen, store.GetLaunchInfo(store.AddSession(project, local, "Deuxième")).Options);
        Assert.Equal(general, store.GetLaunchInfo(store.AddSession(project, other, "Ailleurs")).Options);

        // Choix du lancement retenus par la session seule : sa reprise les garde, même après un changement du réglage général.
        var resumed = store.AddSession(project, other, "Reprise");
        store.SetSessionOptions(resumed, general);
        Assert.Null(other.LaunchOptions);
        general = new SessionOptions { Model = "haiku" };
        store.SetState(resumed, SessionState.Running);
        store.SetState(resumed, SessionState.Ended);
        var reloaded = new WorkspaceStore(paths) { DefaultLaunchOptions = () => general };
        var info = reloaded.GetLaunchInfo(reloaded.Sessions.Single(s => s.Id == resumed.Id));
        Assert.True(info.Resume);
        Assert.Equal(new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "opus", Effort = "high" }, info.Options);
        Assert.Equal(general, reloaded.GetLaunchInfo(reloaded.AddSession(reloaded.Workspace.Projects[0],
            reloaded.Workspace.Projects[0].Environments.Single(e => e.Id == other.Id), "Nouvelle")).Options);
    }

    [Fact]
    public void LaunchOptions_ClaudeSession_DropsModelOfAnotherAgent()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var environment = project.Environments.Single();
        var mistralOptions = new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "mistral-large-4-0", Effort = "medium" };

        // Session Claude lancée avec le modèle d'un autre agent : modèle par défaut de Claude Code, le reste gardé.
        var claude = store.AddSession(project, environment, "Claude");
        store.SetSessionOptions(claude, mistralOptions);
        var expected = mistralOptions with { Model = "" };
        Assert.Equal(expected, store.GetLaunchInfo(claude).Options);
        Assert.Equal(expected, store.LaunchOptionsOf(claude));

        // Session Mistral : ses choix tels quels.
        var mistral = store.AddSession(project, environment, "Mistral", provider: SessionProvider.Mistral);
        store.SetSessionOptions(mistral, mistralOptions);
        Assert.Equal(mistralOptions, store.GetLaunchInfo(mistral).Options);
        Assert.Null(environment.LaunchOptions);
    }

    [Fact]
    public void LaunchOptions_DefaultChoicesWrittenByOlderVersions_FollowTheGeneralSetting()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var untouched = project.Environments.Single();
        var chosen = store.AddEnvironment(project, "Choisi", []);
        // Versions antérieures : choix par défaut écrits dans chaque environnement.
        untouched.LaunchOptions = new SessionOptions();
        chosen.LaunchOptions = new SessionOptions { PermissionMode = PermissionMode.AcceptEdits };
        store.Save();
        Assert.Contains("\"permission_mode\": \"manual\"", File.ReadAllText(paths.WorkspaceFile));

        var general = new SessionOptions { PermissionMode = PermissionMode.Auto, Effort = "max" };
        var reloaded = new WorkspaceStore(paths) { DefaultLaunchOptions = () => general };
        var environments = reloaded.Workspace.Projects.Single().Environments;
        Assert.Equal(general, reloaded.LaunchOptionsOf(environments.Single(e => e.Id == untouched.Id)));
        Assert.Equal(PermissionMode.AcceptEdits, reloaded.LaunchOptionsOf(environments.Single(e => e.Id == chosen.Id)).PermissionMode);
    }

    [Fact]
    public void Delete_Group_RemovesNestedProjectsAndTheirSessions()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var outer = store.AddGroup(null, "A");
        var inner = store.AddGroup(outer, "B");
        var project = store.AddProject(inner, "P", "C:\\P");
        store.AddSession(project, project.Environments.Single(), "S");
        var other = store.AddProject(null, "Q", "C:\\Q");
        var otherEnvironment = other.Environments.Single();
        var kept = store.AddSession(other, otherEnvironment, "T");

        Assert.Single(store.SessionsInside(outer));
        store.Delete(outer);

        Assert.Empty(store.Workspace.Groups);
        Assert.Equal([other], store.Workspace.AllProjects());
        Assert.Equal([kept], store.Sessions);
    }

    [Fact]
    public void RemoveSessionsWithoutTranscript_KeepsNeverStartedAndUnreachableFolders()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var projectsRoot = Path.Combine(temp.Path, "projects");
        var project = store.AddProject(null, "P", @"C:\P");
        var local = project.Environments.Single();
        var elsewhere = store.AddEnvironment(project, "Disque absent", new() { ["DISK"] = "absent" });
        Session Started(EnvironmentProfile environment, string name)
        {
            var session = store.AddSession(project, environment, name);
            store.SetState(session, SessionState.Running);
            store.SetState(session, SessionState.Ended);
            return session;
        }
        var kept = Started(local, "Gardée");
        var lost = Started(local, "Purgée");
        store.SetArchived(lost, true);
        var unreachable = Started(elsewhere, "Disque absent");
        var neverStarted = store.AddSession(project, local, "Jamais lancée");
        var transcript = TranscriptLocator.Expected(projectsRoot, project.Folder, kept.ClaudeSessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllText(transcript, "");

        var removed = store.RemoveSessionsWithoutTranscript(variables =>
            variables.ContainsKey("DISK") ? Path.Combine(temp.Path, "absent") : projectsRoot);

        Assert.Equal(1, removed);
        Assert.Equal([kept.Id, unreachable.Id, neverStarted.Id], new WorkspaceStore(paths).Sessions.Select(s => s.Id));
    }

    [Fact]
    public void RemoveSessionsWithoutTranscript_RemovesArchivedMistralSessionsWithoutThread()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var store = new WorkspaceStore(paths);
        var project = store.AddProject(null, "P", @"C:\P");
        var environment = project.Environments.Single();
        Session Mistral(string name, string vibeId, bool archived)
        {
            var session = store.AddSession(project, environment, name);
            session.Provider = SessionProvider.Mistral;
            session.VibeSessionId = vibeId;
            store.SetState(session, SessionState.Running);
            store.SetState(session, SessionState.Ended);
            store.SetArchived(session, archived);
            return session;
        }
        var withThread = Mistral("Fil gardé", "a", archived: true);
        var deleted = Mistral("Fil supprimé", "b", archived: true);
        var shown = Mistral("Non archivée", "c", archived: false);
        Directory.CreateDirectory(paths.VibeThreadsDirectory);
        File.WriteAllText(Path.Combine(paths.VibeThreadsDirectory, "a.json"), "[]");

        var removed = store.RemoveSessionsWithoutTranscript(_ => Path.Combine(temp.Path, "projects"));

        Assert.Equal(1, removed);
        Assert.Equal([withThread.Id, shown.Id], new WorkspaceStore(paths).Sessions.Select(s => s.Id));
        Assert.DoesNotContain(deleted.Id, store.Sessions.Select(s => s.Id));
    }

    [Fact]
    public void LaunchInfo_ResumesOnlyAfterFirstStart()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "P", "C:\\P");
        var environment = project.Environments.Single();
        store.UpdateEnvironment(environment, "Local", new() { ["A"] = "1" });
        var session = store.AddSession(project, environment, "S");

        var first = store.GetLaunchInfo(session);
        store.SetState(session, SessionState.Running);
        store.SetState(session, SessionState.Ended);
        var second = store.GetLaunchInfo(session);

        Assert.False(first.Resume);
        Assert.True(second.Resume);
        Assert.Equal("C:\\P", second.WorkingDirectory);
        Assert.Equal("1", second.EnvironmentVariables["A"]);
        Assert.Equal(session.ClaudeSessionId, second.ClaudeSessionId);
    }

    [Fact]
    public void Load_UnreadableFile_IsSetAsideAndNotOverwritten()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        File.WriteAllText(paths.WorkspaceFile, "{ pas du json");

        var store = new WorkspaceStore(paths);

        Assert.Empty(store.Workspace.Groups);
        Assert.Single(Directory.GetFiles(temp.Path, "workspace.json.illisible-*"));
    }

    [Theory]
    [InlineData("A=1\r\n\r\n# commentaire\nB = x=y", 0)]
    [InlineData("A=1\n=2", 2)]
    [InlineData("SANS EGAL", 1)]
    public void EnvironmentVariablesText_Parse(string text, int expectedErrorLine)
    {
        var variables = EnvironmentVariablesText.Parse(text, out var errorLine);

        Assert.Equal(expectedErrorLine, errorLine);
        if (expectedErrorLine == 0)
        {
            Assert.Equal("1", variables!["A"]);
            Assert.Equal(" x=y", variables["B"]);
        }
    }
}
