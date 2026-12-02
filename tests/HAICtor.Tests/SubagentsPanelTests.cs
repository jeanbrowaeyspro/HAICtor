using HAICtor.Core.Model;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Volet des sous-agents : fichiers propres à chaque sous-agent et modèle de vue, sur des lignes synthétiques.</summary>
public sealed class SubagentsPanelTests
{
    /// <summary>Échange d'un sous-agent : consigne, réflexion, texte, outil, erreur, compte rendu.</summary>
    private static readonly string[] AgentLines =
    [
        Prompt("Lire le fichier", sidechain: true),
        MetaPrompt("rappel du système"),
        Assistant(null, 100, seconds: 1, sidechain: true, blocks: Thinking("je réfléchis")),
        Assistant(null, 100, seconds: 2, sidechain: true, blocks: TextBlock("Je lis.")),
        Assistant("tool_use", 100, seconds: 3, sidechain: true, blocks: ToolUse("r1", "Read", new { file_path = @"C:\a.txt", limit = 10 })),
        ToolResult("r1", seconds: 4, text: "contenu", sidechain: true),
        Assistant("tool_use", 100, seconds: 5, sidechain: true, blocks: ToolUse("b1", "Bash", new { command = "x" })),
        ToolResult("b1", seconds: 6, isError: true, text: "introuvable", sidechain: true),
        Assistant("end_turn", 100, seconds: 7, sidechain: true, blocks: TextBlock("Terminé : 3 lignes.")),
    ];

    private static SubagentInfo Info(string toolUseId, string? agentId, SubagentState state, int startSeconds = 0, int? endSeconds = null) =>
        new(toolUseId, agentId, "Lecture " + toolUseId, Start.AddSeconds(startSeconds),
            endSeconds is { } end ? Start.AddSeconds(end) : null, state);

    private static TranscriptSnapshot Snapshot(IReadOnlyList<SubagentInfo> subagents, IReadOnlyList<TranscriptTask>? tasks = null) =>
        new(SessionState.Running, null, null, SessionTranscript.DefaultContextWindow, subagents, tasks ?? []);

    /// <summary>Fichier .jsonl d'une session et dossier de ses sous-agents.</summary>
    private sealed class SessionFiles : IDisposable
    {
        private readonly TempDirectory _temp = new();

        public SessionFiles()
        {
            TranscriptPath = Path.Combine(_temp.Path, "C--Projet", Guid.NewGuid() + ".jsonl");
            Directory.CreateDirectory(SubagentFiles.Folder(TranscriptPath));
        }

        public string TranscriptPath { get; }

        public string Agent(string agentId, string toolUseId, params string[] lines)
        {
            var path = Path.Combine(SubagentFiles.Folder(TranscriptPath), $"agent-{agentId}.jsonl");
            File.WriteAllText(Path.ChangeExtension(path, ".meta.json"),
                $"{{\"agentType\":\"general-purpose\",\"description\":\"d\",\"toolUseId\":\"{toolUseId}\",\"model\":\"opus\"}}");
            File.WriteAllLines(path, lines);
            return path;
        }

        public void Dispose() => _temp.Dispose();
    }

    [Fact]
    public void SubagentTranscript_KeepsExchangesToolsAndResult()
    {
        var transcript = new SubagentTranscript();
        foreach (var line in AgentLines)
            transcript.Apply(line);
        transcript.Apply("{\"type\":\"assistant\",\"mess");

        Assert.Equal(
        [
            TranscriptEntryKind.Prompt, TranscriptEntryKind.Text, TranscriptEntryKind.ToolUse, TranscriptEntryKind.ToolResult,
            TranscriptEntryKind.ToolUse, TranscriptEntryKind.ToolError, TranscriptEntryKind.Text,
        ], transcript.Entries.Select(e => e.Kind));
        var read = transcript.Entries[2];
        Assert.Equal("Read", read.Title);
        Assert.Equal("file_path: C:\\a.txt\nlimit: 10", read.Text);
        Assert.Equal(Start.AddSeconds(3), read.Time);
        Assert.Equal("Read", transcript.Entries[3].Title);
        Assert.Equal("Bash", transcript.Entries[5].Title);
        Assert.Equal("Terminé : 3 lignes.", transcript.Result);

        // Compte rendu rendu par l'outil de fin : il prime sur le dernier texte.
        transcript.Apply(Assistant("tool_use", 100, sidechain: true, blocks: ToolUse("h1", "SubagentHandback", new { message = "Compte rendu" })));
        Assert.Equal("Compte rendu", transcript.Result);

        transcript.Reset();
        Assert.Empty(transcript.Entries);
        Assert.Null(transcript.Result);

        var huge = new string('x', SubagentTranscript.MaxTextLength + 10);
        transcript.Apply(ToolResult("z", text: huge, sidechain: true));
        Assert.True(transcript.Entries[0].Text.Length < huge.Length);
    }

    [Fact]
    public void SubagentFiles_FindsByAgentIdOrByLaunchingTool()
    {
        using var files = new SessionFiles();
        var folder = SubagentFiles.Folder(files.TranscriptPath);
        Assert.Equal(Path.Combine(Path.ChangeExtension(files.TranscriptPath, null), "subagents"), folder);

        var path = files.Agent("a1", "toolu_1", AgentLines);
        Assert.Equal(path, SubagentFiles.Find(folder, Info("autre", "a1", SubagentState.Completed)));
        // Sous-agent au premier plan encore en cours : son identifiant n'est pas encore connu.
        Assert.Equal(path, SubagentFiles.Find(folder, Info("toolu_1", null, SubagentState.Running)));
        Assert.Null(SubagentFiles.Find(folder, Info("toolu_2", null, SubagentState.Running)));
        Assert.Null(SubagentFiles.Find(Path.Combine(folder, "absent"), Info("toolu_1", null, SubagentState.Running)));
        Assert.Equal(new SubagentMeta("general-purpose", "opus"), SubagentFiles.ReadMeta(path));
    }

    [Fact]
    public void Panel_ListsSubagentsAndTicksRunningOnes()
    {
        var now = Start.AddSeconds(65);
        var panel = new SubagentsPanelViewModel(() => now);
        Assert.False(panel.HasSubagents);

        panel.Show(Snapshot(
            [Info("t1", "a1", SubagentState.Completed, 0, 12), Info("t2", null, SubagentState.Running, 5)],
            [new TranscriptTask("1", "Écrire", "Écriture", TranscriptTaskStatus.InProgress)]), @"C:\x\s.jsonl");

        Assert.True(panel.HasSubagents);
        var (done, running) = (panel.Subagents[0], panel.Subagents[1]);
        Assert.Equal("0:12", done.ElapsedText);
        Assert.Equal("1:00", running.ElapsedText);
        Assert.Equal(SubagentState.Running, running.State);

        var changes = new List<string?>();
        running.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        now = now.AddSeconds(0.5);
        panel.Tick();
        Assert.Empty(changes);
        now = now.AddSeconds(3600);
        panel.Tick();
        Assert.Equal("1:01:00", running.ElapsedText);
        Assert.Equal("0:12", done.ElapsedText);

        // Nouvel état : les lignes existantes sont mises à jour en place.
        panel.Show(Snapshot([Info("t1", "a1", SubagentState.Completed, 0, 12), Info("t2", "a2", SubagentState.Failed, 5, 20)]), @"C:\x\s.jsonl");
        Assert.Same(running, panel.Subagents[1]);
        Assert.Equal(SubagentState.Failed, running.State);
        Assert.Equal("0:15", running.ElapsedText);

        panel.Show(null, null);
        Assert.Empty(panel.Subagents);
        Assert.False(panel.HasSubagents);
    }

    [Fact]
    public void Panel_GroupsRunningFirstAndFinishedCollapsedAndMovesEndedSubagents()
    {
        var panel = new SubagentsPanelViewModel(() => Start.AddSeconds(30));
        Assert.Equal([panel.Running, panel.Finished], panel.Groups);
        Assert.True(panel.Running.IsExpanded);
        Assert.False(panel.Finished.IsExpanded);

        panel.Show(Snapshot(
        [
            Info("t1", "a1", SubagentState.Completed, 0, 5), Info("t2", null, SubagentState.Running, 1),
            Info("t3", "a3", SubagentState.Failed, 2, 6), Info("t4", null, SubagentState.Running, 3),
        ]), @"C:\x\s.jsonl");
        string[] Ids(SubagentGroupViewModel group) => group.Items.Select(item => item.Info.ToolUseId).ToArray();
        Assert.Equal(["t2", "t4"], Ids(panel.Running));
        Assert.Equal(["t1", "t3"], Ids(panel.Finished));
        Assert.Equal(2, panel.Finished.Count);

        // L'état déplié choisi reste pour une autre session.
        panel.Finished.ToggleCommand.Execute(null);
        panel.Show(Snapshot([Info("t9", null, SubagentState.Running)]), @"C:\x\autre.jsonl");
        Assert.True(panel.Finished.IsExpanded);
        Assert.False(panel.Finished.HasItems);

        // Sous-agent qui se termine pendant que son détail est ouvert : il passe dans "Terminés", toujours choisi.
        panel.Show(Snapshot([Info("t1", "a1", SubagentState.Running), Info("t2", null, SubagentState.Running, 1)]), @"C:\x\s.jsonl");
        panel.Running.Selected = panel.Running.Items[1];
        var opened = panel.Selected!;
        Assert.Equal("t2", opened.Info.ToolUseId);
        panel.Show(Snapshot([Info("t1", "a1", SubagentState.Running), Info("t2", "a2", SubagentState.Completed, 1, 9)]), @"C:\x\s.jsonl");
        Assert.Equal(["t1"], Ids(panel.Running));
        Assert.Equal(["t2"], Ids(panel.Finished));
        Assert.Same(opened, panel.Finished.Selected);
        Assert.Null(panel.Running.Selected);
        Assert.Same(opened, panel.Selected);

        panel.CloseDetailCommand.Execute(null);
        Assert.Null(panel.Finished.Selected);
    }

    [Fact]
    public void Panel_OpensDetailAndFollowsTheRunningSubagent()
    {
        using var files = new SessionFiles();
        var path = files.Agent("a1", "t1", AgentLines[..4]);
        var panel = new SubagentsPanelViewModel(() => Start.AddSeconds(10));
        panel.Show(Snapshot([Info("t1", null, SubagentState.Running)]), files.TranscriptPath);

        panel.Selected = panel.Subagents[0];
        var detail = Assert.IsType<SubagentDetailViewModel>(panel.Detail);
        Assert.True(panel.IsDetailOpen);
        Assert.False(detail.IsFileMissing);
        Assert.Equal("general-purpose - opus", detail.AgentType);
        Assert.Equal(2, detail.Entries.Count);
        Assert.Null(detail.Result);

        File.AppendAllLines(path, AgentLines[4..]);
        panel.Tick();
        Assert.Equal(7, detail.Entries.Count);
        Assert.Null(detail.Result);

        // Fin du sous-agent : le résultat apparaît, le détail reste ouvert.
        panel.Show(Snapshot([Info("t1", "a1", SubagentState.Completed, 0, 8)]), files.TranscriptPath);
        Assert.Same(detail, panel.Detail);
        Assert.Equal("Terminé : 3 lignes.", detail.Result);

        panel.CloseDetailCommand.Execute(null);
        Assert.Null(panel.Detail);
        Assert.Null(panel.Selected);

        // Fichier absent : le détail l'indique, une autre session referme le détail.
        panel.Show(Snapshot([Info("t1", "a1", SubagentState.Completed, 0, 8), Info("t9", null, SubagentState.Running)]), files.TranscriptPath);
        panel.Selected = panel.Subagents[1];
        Assert.True(panel.Detail!.IsFileMissing);
        panel.Show(Snapshot([]), Path.Combine(Path.GetDirectoryName(files.TranscriptPath)!, "autre.jsonl"));
        Assert.Null(panel.Detail);
        Assert.Empty(panel.Subagents);
    }
}
