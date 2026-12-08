using System.ComponentModel;
using System.Text.Json.Nodes;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Nom des sessions repris du titre que Claude Code écrit dans le fichier .jsonl.</summary>
public sealed class SessionTitleTests
{
    private static string? TitleOf(params string[] lines)
    {
        var transcript = new SessionTranscript();
        foreach (var line in lines)
            transcript.Apply(line);
        return transcript.Snapshot().Title;
    }

    [Fact]
    public void Title_CustomThenAiThenFirstPrompt_LastLineWins()
    {
        var prompt = TranscriptLines.Prompt("Corrige le calcul de la cote");
        Assert.Null(TitleOf(TranscriptLines.MetaPrompt("rappel")));
        Assert.Equal("Corrige le calcul de la cote", TitleOf(TranscriptLines.MetaPrompt("rappel"), prompt, TranscriptLines.Prompt("Second")));
        Assert.Equal("Calcul de cote", TitleOf(prompt, TranscriptLines.AiTitle("Calcul"), TranscriptLines.AiTitle("Calcul de cote")));
        Assert.Equal("Réglage", TitleOf(prompt, TranscriptLines.CustomTitle("Réglage"), TranscriptLines.AiTitle("Calcul")));
        // Titre vide : plus de titre donné par l'utilisateur.
        Assert.Equal("Calcul", TitleOf(prompt, TranscriptLines.CustomTitle("Réglage"), TranscriptLines.AiTitle("Calcul"), TranscriptLines.CustomTitle("")));
    }

    [Fact]
    public void Title_FirstPrompt_OnOneLineAndCutAtAWord()
    {
        var title = TitleOf(TranscriptLines.Prompt("Ajoute un réglage\n\nde la vitesse du chariot pour la première passe de sciage du bois"));
        Assert.Equal("Ajoute un réglage de la vitesse du chariot pour la première…", title);
    }

    [Fact]
    public void Read_TitlesFromTheEnd_FirstPromptFromTheStart()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.jsonl");
        // Plus long que la fin lue : le premier message n'y est pas.
        var filler = Enumerable.Repeat(TranscriptLines.MetaPrompt(new string('x', 1000)), 400);
        File.WriteAllLines(path, filler.Prepend(TranscriptLines.Prompt("Premier message")));
        Assert.Equal("Premier message", TranscriptTitle.Read(path));

        File.AppendAllLines(path, [TranscriptLines.AiTitle("Titre de Claude")]);
        Assert.Equal("Titre de Claude", TranscriptTitle.Read(path));
        Assert.Null(TranscriptTitle.Read(Path.Combine(temp.Path, "absent.jsonl")));
    }

    [Fact]
    public void Append_WritesTheCustomTitleLineOfClaudeCode()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.jsonl");
        var id = Guid.NewGuid();
        // Dernière ligne sans saut de ligne : la ligne ajoutée commence sur une nouvelle ligne.
        File.WriteAllText(path, TranscriptLines.AiTitle("Calcul"));

        Assert.True(TranscriptTitle.Append(path, id, "Réglage\nété"));

        var lines = File.ReadAllLines(path);
        Assert.Equal($"{{\"type\":\"custom-title\",\"customTitle\":\"Réglage été\",\"sessionId\":\"{id:D}\"}}", lines[^1]);
        Assert.Equal(2, lines.Length);
        Assert.Equal("Réglage été", TranscriptTitle.Read(path));
        Assert.False(TranscriptTitle.Append(Path.Combine(temp.Path, "absent.jsonl"), id, "Réglage"));
        Assert.Equal("/rename Réglage été", TranscriptTitle.RenameCommand(" Réglage\tété "));
    }

    [Theory]
    [InlineData("Session du 16/11/2026 08:32", true)]
    [InlineData("Session du 16/11/2026 08:32 (compactée)", true)]
    [InlineData("Session 11/16/2026 8:32 AM", true)]
    [InlineData("Session 11/16/2026 8:32 AM (compacted)", true)]
    [InlineData("Réglage chariot", false)]
    [InlineData("Session du chariot", false)]
    public void IsAutomatic_RecognisesNamesGivenByHaictor(string name, bool automatic) =>
        Assert.Equal(automatic, SessionNames.IsAutomatic(name));

    [Fact]
    public void ApplyTitle_KeepsChosenNameAndCompactedSuffix()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var environment = Assert.Single(project.Environments);
        var automatic = store.AddSession(project, environment, SessionNames.Compacted("Session du 16/11/2026 08:32"), nameChosen: false);
        var chosen = store.AddSession(project, environment, "Mon nom");
        var renames = new List<SessionRename>();
        store.SessionRenamed += (_, rename) => renames.Add(rename);

        Assert.True(store.ApplyTitle(automatic, "Calcul"));
        Assert.False(store.ApplyTitle(automatic, "Calcul"));
        Assert.False(store.ApplyTitle(automatic, null));
        Assert.False(store.ApplyTitle(chosen, "Calcul"));
        Assert.Equal(("Calcul (compacted)", false), (automatic.Name, automatic.NameChosen));
        Assert.Equal("Mon nom", chosen.Name);

        store.Rename(automatic, "Choisi");
        Assert.False(store.ApplyTitle(automatic, "Autre"));
        Assert.Equal(
            [new SessionRename(automatic, "Session du 16/11/2026 08:32 (compacted)", false), new SessionRename(automatic, "Calcul (compacted)", true)],
            renames);
        var reloaded = new WorkspaceStore(new AppPaths(temp.Path)).Sessions;
        Assert.Equal([("Choisi", true), ("Mon nom", true)], reloaded.Select(s => (s.Name, s.NameChosen)));
    }

    [Fact]
    public void Migration_NamesGivenByHaictorAreAutomatic()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.SessionsFile)!);
        File.WriteAllText(paths.SessionsFile,
            """{"version":1,"sessions":[{"name":"Session du 16/11/2026 08:32 (compactée)"},{"name":"Réglage chariot"}]}""");

        var store = new WorkspaceStore(paths);

        Assert.Equal([false, true], store.Sessions.Select(s => s.NameChosen));
        Assert.Contains("\"version\": 2", File.ReadAllText(paths.SessionsFile));
    }

    [Fact]
    public void Sidebar_RenameIsChosen_TitleShownWithoutRebuild()
    {
        using var temp = new TempDirectory();
        var store = new WorkspaceStore(new AppPaths(temp.Path));
        var project = store.AddProject(null, "Machine", @"C:\Travail\Machine");
        var session = store.AddSession(project, Assert.Single(project.Environments), "Session du 16/11/2026 08:32", nameChosen: false);
        var dialogs = new ScriptedDialogs();
        using var sidebar = new SidebarViewModel(store, new AppSettings(), dialogs);
        var node = sidebar.AllNodes().OfType<SessionNode>().Single();
        var changed = new List<string?>();
        ((INotifyPropertyChanged)node).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        store.ApplyTitle(session, "Calcul");
        Assert.Equal("Calcul", node.Name);
        Assert.Contains(nameof(TreeNode.Name), changed);

        dialogs.Answers.Enqueue("Mon nom");
        node.Actions.Single(a => a.Header == "Rename").Command.Execute(null);
        Assert.True(session.NameChosen);
        Assert.False(store.ApplyTitle(session, "Autre"));
        Assert.Equal("Mon nom", sidebar.AllNodes().OfType<SessionNode>().Single().Name);
    }

    [Fact]
    public void ClaudeApp_TitleFollowsUnlessChangedInTheApp()
    {
        using var temp = new TempDirectory();
        var appRoot = Path.Combine(temp.Path, "Claude-Data");
        var folder = Path.Combine(appRoot, "claude_essai", "claude-code-sessions", "compte", "organisation");
        Directory.CreateDirectory(folder);
        var store = new WorkspaceStore(new AppPaths(Path.Combine(temp.Path, "haictor")));
        var project = store.AddProject(null, "Machine", temp.Path);
        var session = store.AddSession(project, project.Environments[0], "Session du 16/11/2026 08:32", nameChosen: false);
        var file = Path.Combine(folder, "local_essai.json");
        File.WriteAllText(file, $$"""{"sessionId":"local_essai","cliSessionId":"{{session.ClaudeSessionId}}","cwd":"C:\\Machine","title":"Session du 16/11/2026 08:32","titleSource":"user","model":"claude-opus-5-5"}""");
        store.LinkAppSession(session, "local_essai");
        var sync = new ClaudeAppSync(store, appRoot, Path.Combine(temp.Path, "projects"));
        store.SessionRenamed += (_, rename) => sync.Retitle(rename);
        string Field(string name) => JsonNode.Parse(File.ReadAllText(file))![name]!.GetValue<string>();

        // Titre de Claude pris avant la lecture du dossier : rattrapé à la lecture suivante.
        store.ApplyTitle(session, "Calcul");
        Assert.Equal("Session du 16/11/2026 08:32", Field("title"));
        sync.Apply(sync.Scan(), register: true);
        Assert.Equal(("Calcul", "auto", "claude-opus-5-5"), (Field("title"), Field("titleSource"), Field("model")));

        store.Rename(session, "Réglage été");
        Assert.Equal(("Réglage été", "user"), (Field("title"), Field("titleSource")));

        // Titre changé dans l'application : gardé.
        File.WriteAllText(file, File.ReadAllText(file).Replace("Réglage été", "Choisi dans l'application"));
        store.Rename(session, "Autre");
        Assert.Equal("Choisi dans l'application", Field("title"));
    }
}
