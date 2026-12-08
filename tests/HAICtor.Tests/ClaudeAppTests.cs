using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Model;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>Sessions partagées avec l'application Claude, sur un faux dossier de l'application dans un dossier temporaire.</summary>
public sealed class ClaudeAppTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public ClaudeAppTests()
    {
        AppRoot = Path.Combine(_temp.Path, "Claude-Data");
        SessionsFolder = Path.Combine(AppRoot, "claude_essai", "claude-code-sessions", Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        ProjectsRoot = Path.Combine(_temp.Path, "projects");
        Store = new WorkspaceStore(new AppPaths(Path.Combine(_temp.Path, "haictor")));
    }

    private string AppRoot { get; }
    private string SessionsFolder { get; }
    private string ProjectsRoot { get; }
    private WorkspaceStore Store { get; }

    public void Dispose() => _temp.Dispose();

    private string Folder(string name)
    {
        var folder = Path.Combine(_temp.Path, name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Fichier de session écrit comme l'application (JSON compact, accents bruts).</summary>
    private string WriteAppSession(Guid cli, string cwd, string title, bool archived = false)
    {
        Directory.CreateDirectory(SessionsFolder);
        var id = "local_" + Guid.NewGuid();
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["sessionId"] = id,
            ["cliSessionId"] = cli.ToString(),
            ["cwd"] = cwd,
            ["originCwd"] = cwd,
            ["createdAt"] = 1794555349606L,
            ["lastActivityAt"] = 1794575960775L,
            ["model"] = "claude-opus-5-5",
            ["effort"] = "high",
            ["isArchived"] = archived,
            ["title"] = title,
        });
        File.WriteAllText(Path.Combine(SessionsFolder, id + ".json"), json, new UTF8Encoding(false));
        return id;
    }

    private void WriteTranscript(string cwd, Guid cli, string content = "{}\n")
    {
        var file = TranscriptLocator.Expected(ProjectsRoot, cwd, cli);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private ClaudeAppSync Sync() => new(Store, AppRoot, ProjectsRoot);

    private bool Apply(ClaudeAppSync sync, bool register = true) => sync.Apply(sync.Scan(), register);

    [Fact]
    public void Read_KeepsValidSessions_IgnoresOtherFiles()
    {
        var cwd = Folder("Scierie");
        var cli = Guid.NewGuid();
        var id = WriteAppSession(cli, cwd, "Réglage des lames");
        WriteAppSession(Guid.NewGuid(), cwd, "Ancienne", archived: true);
        File.WriteAllText(Path.Combine(SessionsFolder, "local_abime.json"), "{\"sessionId\":");
        File.WriteAllText(Path.Combine(SessionsFolder, "deleted_" + Guid.NewGuid()), "1794555349606");
        File.WriteAllText(Path.Combine(SessionsFolder, "archived-sessions.idx"), "{\"v\":1,\"archived\":[]}");

        var folder = ClaudeAppFolder.Find(AppRoot);
        Assert.NotNull(folder);
        var sessions = folder.ReadAll();

        Assert.Equal(2, sessions.Count);
        var session = sessions.Single(s => s.AppSessionId == id);
        Assert.Equal((cli, cwd, "Réglage des lames", false, "claude-opus-5-5"),
            (session.CliSessionId, session.Cwd, session.Title, session.IsArchived, session.Model));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1794555349606L).LocalDateTime, session.CreatedAt);
        Assert.Null(ClaudeAppFolder.Find(Path.Combine(_temp.Path, "absent")));
    }

    [Fact]
    public void Import_PlacesByFolder_WithoutDuplicates()
    {
        var known = Folder("Scierie");
        var project = Store.AddProject(null, "Scierie", known + "\\");
        var other = Folder("Autre");
        var inProject = Guid.NewGuid();
        var unclassified = Guid.NewGuid();
        var archived = Guid.NewGuid();
        var withoutTranscript = Guid.NewGuid();
        WriteAppSession(inProject, known.ToUpperInvariant(), "Dans le projet");
        WriteAppSession(unclassified, other, "");
        WriteAppSession(archived, known, "Archivée", archived: true);
        WriteAppSession(withoutTranscript, known, "Sans fichier");
        WriteTranscript(known.ToUpperInvariant(), inProject);
        WriteTranscript(other, unclassified);
        WriteTranscript(known, archived);
        var sync = Sync();

        Assert.True(Apply(sync, register: false));
        Assert.False(Apply(sync, register: false));

        Assert.Equal(3, Store.Sessions.Count);
        var placed = Store.Sessions.Single(s => s.ClaudeSessionId == inProject);
        Assert.Equal((project.Id, "Dans le projet", false, false), (placed.ProjectId, placed.Name, placed.NeverStarted, placed.IsArchived));
        // Archivée dans l'application : reprise dans les sessions archivées de HAICtor, à la place de son dossier.
        var archivedSession = Store.Sessions.Single(s => s.ClaudeSessionId == archived);
        Assert.Equal((project.Id, "Archivée", true), (archivedSession.ProjectId, archivedSession.Name, archivedSession.IsArchived));
        Assert.DoesNotContain(archivedSession, Store.SessionsOf(project.Environments[0]));
        Assert.Equal(archivedSession, Store.ArchivedSessions().Single().Session);
        var loose = Store.Sessions.Single(s => s.ClaudeSessionId == unclassified);
        var group = Store.Workspace.Groups.Single();
        var looseProject = Assert.Single(group.Projects);
        Assert.Equal(("Unclassified", "Autre", other, looseProject.Id, "Autre"),
            (group.Name, looseProject.Name, looseProject.Folder, loose.ProjectId, loose.Name));
        Assert.True(Store.GetLaunchInfo(loose).Resume);

        // Supprimée dans HAICtor : pas reprise à la lecture suivante, même après redémarrage.
        Store.Delete(loose);
        var reopened = new WorkspaceStore(Store.Paths);
        var again = new ClaudeAppSync(reopened, AppRoot, ProjectsRoot);
        again.Apply(again.Scan(), register: false);
        Assert.DoesNotContain(reopened.Sessions, s => s.ClaudeSessionId == unclassified);
    }

    [Fact]
    public void Archive_InHaictor_FollowedInTheApp()
    {
        var cwd = Folder("Scierie");
        var cli = Guid.NewGuid();
        var id = WriteAppSession(cli, cwd, "Réglage");
        WriteTranscript(cwd, cli);
        var sync = Sync();
        Store.SessionArchivedChanged += (_, session) => sync.Rearchive(session);
        Apply(sync, register: false);
        var session = Store.Sessions.Single(s => s.ClaudeSessionId == cli);
        var file = Path.Combine(SessionsFolder, id + ".json");
        JsonNode Read() => JsonNode.Parse(File.ReadAllText(file))!;

        Store.SetArchived(session, true);
        Assert.Equal((true, "Réglage", "high"),
            (Read()["isArchived"]!.GetValue<bool>(), Read()["title"]!.GetValue<string>(), Read()["effort"]!.GetValue<string>()));
        Store.SetArchived(session, false);
        Assert.False(Read()["isArchived"]!.GetValue<bool>());
    }

    [Fact]
    public void Import_WorktreeAndScratch_GoToTheirSubgroups()
    {
        var worktree = Folder(@"Outil\.claude\worktrees\essai-1");
        var scratch = Folder(@"Claude-Data\scratch-workspaces\abc\scratch-2026-11-17-a1");
        var inWorktree = Guid.NewGuid();
        var withoutFolder = Guid.NewGuid();
        WriteAppSession(inWorktree, worktree, "Essai");
        WriteAppSession(withoutFolder, scratch, "Question libre");
        WriteTranscript(worktree, inWorktree);
        WriteTranscript(scratch, withoutFolder);

        Assert.True(Apply(Sync(), register: false));

        var unclassified = Store.Workspace.Groups.Single();
        Assert.Empty(unclassified.Projects);
        Project Single(string group) => unclassified.Groups.Single(g => g.Name == group).Projects.Single();
        Assert.Equal(2, unclassified.Groups.Count);
        Assert.Equal(("essai-1", worktree), (Single("Worktrees").Name, Single("Worktrees").Folder));
        Assert.Equal(("Question libre", scratch), (Single("Sessions without a folder").Name, Single("Sessions without a folder").Folder));
    }

    [Fact]
    public void Tidy_MergesIntoClassifiedProject_AndFilesOlderProjects()
    {
        var other = Folder("Autre");
        var scratch = Folder(@"scratch-workspaces\abc\scratch-2026-10-12-a7");
        var cli = Guid.NewGuid();
        WriteAppSession(cli, other, "Réglage");
        WriteTranscript(other, cli);
        var sync = Sync();
        Assert.True(Apply(sync, register: false));
        var unclassified = Store.Workspace.Groups.Single();
        // Projet rangé à la racine du groupe par une version précédente.
        var old = Store.AddProject(unclassified, "scratch-2026-10-12-a7", scratch);
        Store.AddSession(old, old.Environments[0], "Ancienne question");

        var group = Store.AddGroup(null, "Clients");
        var classified = Store.AddProject(group, "Client", other + "\\");
        Assert.True(Apply(sync, register: false));
        Assert.False(Apply(sync, register: false));

        var session = Store.Sessions.Single(s => s.ClaudeSessionId == cli);
        Assert.Equal((classified.Id, classified.Environments[0].Id), (session.ProjectId, session.EnvironmentId));
        Assert.Empty(unclassified.Projects);
        var subgroup = Assert.Single(unclassified.Groups);
        Assert.Equal(("Sessions without a folder", old, "Ancienne question"), (subgroup.Name, subgroup.Projects.Single(), old.Name));
    }

    [Fact]
    public void NewProject_GoesToGroupOfNearestClassifiedProjectAbove()
    {
        var rd = Store.AddGroup(null, "R&D");
        Store.AddProject(rd, "Prototype V3", Folder(@"R&D\PrototypeV3\Claude"));
        var clients = Store.AddGroup(null, "Clients");
        Store.AddProject(clients, "Tout", Folder("R&D"));
        var solution = Folder(@"R&D\PrototypeV3\Automatisme\API_Prototype_v3");

        var created = ClaudeAppSync.AddNewProject(Store, solution, "");

        Assert.Equal(("API_Prototype_v3", solution), (created.Name, created.Folder));
        Assert.Equal(rd, Store.Workspace.ParentGroupOf(created));

        // Rien au-dessus : "Non classées", comme avant ; un projet déjà dans "Non classées" ne sert pas de repère.
        var loose = ClaudeAppSync.AddNewProject(Store, Folder("Autre"), "");
        var inside = ClaudeAppSync.AddNewProject(Store, Folder(@"Autre\Sous"), "");
        Assert.True(Store.IsInUnclassified(loose));
        Assert.True(Store.IsInUnclassified(inside));
    }

    [Fact]
    public void Import_InAGroupFolder_BecomesAFreeSessionOfTheGroup()
    {
        var group = Store.AddGroup(null, "Divers");
        var folder = Store.FreeSessionsFolder(group);
        var cli = Guid.NewGuid();
        WriteAppSession(cli, folder.ToUpperInvariant(), "Question libre");
        WriteTranscript(folder, cli);

        Assert.True(Apply(Sync(), register: false));

        var session = Assert.Single(Store.Sessions);
        Assert.Equal((group.Id, group.Id, "Question libre"), (session.ProjectId, session.EnvironmentId, session.Name));
        Assert.Equal([group], Store.Workspace.Groups);
        Assert.Empty(Store.Workspace.AllProjects());
    }

    [Fact]
    public void Register_WritesNewFileOnce_AndNeverRewrites()
    {
        var cwd = Folder("Scierie");
        var project = Store.AddProject(null, "Scierie", cwd);
        var existingCli = Guid.NewGuid();
        var existingId = WriteAppSession(existingCli, cwd, "Déjà dans l'application");
        WriteTranscript(cwd, existingCli);
        var existingFile = Path.Combine(SessionsFolder, existingId + ".json");
        var existingBytes = File.ReadAllBytes(existingFile);
        var linked = Store.AddSession(project, project.Environments[0], "Liée");
        linked.ClaudeSessionId = existingCli;
        var session = Store.AddSession(project, project.Environments[0], "Découpe épicéa");
        Store.SetState(session, SessionState.Running);
        Store.SetState(session, SessionState.Ended);
        Store.AddSession(project, project.Environments[0], "Jamais lancée");
        WriteTranscript(cwd, session.ClaudeSessionId, "{\"message\":{\"model\":\"claude-sonnet-5\"}}\n");
        var sync = Sync();

        Apply(sync);
        Apply(sync);

        Assert.Equal(existingId, linked.AppSessionId);
        Assert.Equal(existingBytes, File.ReadAllBytes(existingFile));
        var files = Directory.GetFiles(SessionsFolder);
        Assert.Equal(2, files.Length);
        var written = files.Single(f => f != existingFile);
        Assert.Equal(session.AppSessionId + ".json", Path.GetFileName(written));
        var bytes = File.ReadAllBytes(written);
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Contains("Découpe épicéa", Encoding.UTF8.GetString(bytes));
        var read = ClaudeAppFolder.Read(written)!;
        Assert.Equal((session.ClaudeSessionId, cwd, "Découpe épicéa", "claude-sonnet-5", "high"),
            (read.CliSessionId, read.Cwd, read.Title, read.Model, read.Effort));
        // Supprimée dans l'application : jamais réinscrite.
        File.Delete(written);
        Apply(sync);
        Assert.False(File.Exists(written));
        Assert.Single(Directory.GetFiles(SessionsFolder));
    }

    /// <summary>Lignes "bridge-session" écrites par Claude Code lancé avec --remote-control.</summary>
    private static string BridgeLines(Guid cli, params string[] bridgeIds) => string.Concat(bridgeIds.Select(id =>
        $"{{\"type\":\"bridge-session\",\"sessionId\":\"{cli}\",\"bridgeSessionId\":\"{id}\",\"lastSequenceNum\":0}}\n"));

    [Fact]
    public void BridgeSession_WrittenAtRegistration_ThenFollowsLatest()
    {
        var cwd = Folder("Scierie");
        var project = Store.AddProject(null, "Scierie", cwd);
        var fresh = Store.AddSession(project, project.Environments[0], "Nouvelle");
        Store.SetState(fresh, SessionState.Running);
        WriteTranscript(cwd, fresh.ClaudeSessionId, BridgeLines(fresh.ClaudeSessionId, "cse_01Premiere"));
        var resumedCli = Guid.NewGuid();
        var resumedId = WriteAppSession(resumedCli, cwd, "Réglage épicéa");
        var resumedFile = Path.Combine(SessionsFolder, resumedId + ".json");
        var originalBytes = File.ReadAllBytes(resumedFile);
        Store.AddSession(project, project.Environments[0], "Reprise").ClaudeSessionId = resumedCli;
        // Reprise fermée ("") puis rouverte : seule la dernière session Remote Control compte.
        WriteTranscript(cwd, resumedCli, BridgeLines(resumedCli, "cse_01Ancienne", "", "cse_01Derniere", ""));
        var sync = Sync();

        Apply(sync, register: false);
        Assert.Equal(originalBytes, File.ReadAllBytes(resumedFile));
        Apply(sync);
        var linkedBytes = File.ReadAllBytes(resumedFile);
        Apply(sync);

        Assert.Equal("session_01Premiere", ClaudeAppFolder.Read(Path.Combine(SessionsFolder, fresh.AppSessionId + ".json"))!.BridgeSessionId);
        Assert.Equal(linkedBytes, File.ReadAllBytes(resumedFile));
        Assert.Contains("Réglage épicéa", Encoding.UTF8.GetString(linkedBytes));
        var linked = JsonNode.Parse(linkedBytes)!.AsObject();
        Assert.Equal("[\"session_01Derniere\"]", linked["bridgeSessionIds"]!.ToJsonString());
        linked.Remove("bridgeSessionIds");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(originalBytes), linked));
        Assert.Equal(2, Directory.GetFiles(SessionsFolder).Length);
    }

    [Fact]
    public void Register_WithoutAppFolder_DoesNothing()
    {
        var cwd = Folder("Scierie");
        var project = Store.AddProject(null, "Scierie", cwd);
        var session = Store.AddSession(project, project.Environments[0], "Seule");
        Store.SetState(session, SessionState.Running);
        Store.SetState(session, SessionState.Ended);
        WriteTranscript(cwd, session.ClaudeSessionId);

        Assert.False(Apply(Sync()));
        Assert.Null(session.AppSessionId);
        Assert.False(Directory.Exists(AppRoot));
    }

    [Fact]
    public void Detector_FindsProcessOrRecentWrite()
    {
        var cli = Guid.NewGuid();
        var transcript = Path.Combine(Folder("projet"), TranscriptLocator.FileName(cli));
        var writtenAt = new DateTime(2026, 11, 13, 10, 0, 0);
        File.WriteAllText(transcript, Exchange(writtenAt));
        File.SetLastWriteTime(transcript, writtenAt);
        ExternalSessionDetector Detector(params string[] lines) => new()
        {
            CommandLines = () => lines,
            Now = () => writtenAt.AddSeconds(20),
        };

        Assert.True(Detector($"claude.exe --output-format stream-json --resume={cli}").IsRunningElsewhere(cli, null, writtenAt));
        Assert.True(Detector().IsRunningElsewhere(cli, transcript, writtenAt.AddMinutes(-5)));
        Assert.False(Detector().IsRunningElsewhere(cli, transcript, writtenAt));
        Assert.False(Detector($"claude.exe --resume {Guid.NewGuid()}").IsRunningElsewhere(cli, null, writtenAt));
        Assert.False(new ExternalSessionDetector { CommandLines = () => [], Now = () => writtenAt.AddMinutes(5) }
            .IsRunningElsewhere(cli, transcript, writtenAt.AddMinutes(-10)));
    }

    /// <summary>Ligne d'échange horodatée du fichier .jsonl (heure UTC, comme Claude Code).</summary>
    private static string Exchange(DateTime at)
        => $$$"""{"type":"user","timestamp":"{{{at.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}}}","message":{"role":"user","content":"Bonjour"}}""" + "\n";

    [Fact]
    public void Detector_IgnoresHaictorOwnShutdownAndForks()
    {
        var cli = Guid.NewGuid();
        var transcript = Path.Combine(Folder("projet"), TranscriptLocator.FileName(cli));
        var lastActiveAt = new DateTime(2026, 11, 19, 10, 11, 58);
        // Claude Code arrêté par HAICtor : lignes sans horodatage ajoutées après le dernier échange.
        File.WriteAllText(transcript, Exchange(lastActiveAt)
            + $$"""{"type":"tools-used","tools":["Read"],"sessionId":"{{cli}}"}""" + "\n"
            + $$"""{"type":"bridge-session","sessionId":"{{cli}}"}""" + "\n");
        var closedAt = lastActiveAt.AddSeconds(12);
        File.SetLastWriteTime(transcript, closedAt);
        var detector = new ExternalSessionDetector
        {
            CommandLines = () => [$"claude.exe -p --resume {cli} --fork-session --no-session-persistence"],
            Now = () => closedAt.AddSeconds(20),
        };

        Assert.False(detector.IsRunningElsewhere(cli, transcript, lastActiveAt));

        // Échange ajouté ailleurs ensuite : la session est bien ouverte ailleurs.
        File.AppendAllText(transcript, Exchange(closedAt));
        File.SetLastWriteTime(transcript, closedAt);
        Assert.True(detector.IsRunningElsewhere(cli, transcript, lastActiveAt));
    }
}
