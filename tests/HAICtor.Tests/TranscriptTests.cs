using System.Text;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Model;
using HAICtor.Core.Transcripts;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Lecture des fichiers .jsonl de Claude Code, sur des lignes synthétiques.</summary>
public sealed class TranscriptTests
{
    private static SessionTranscript Read(params string[] lines)
    {
        var transcript = new SessionTranscript();
        foreach (var line in lines)
            transcript.Apply(line);
        return transcript;
    }

    [Fact]
    public void MetaReminderAfterTurnEnd_DoesNotRestartTheTurn()
    {
        // Rappel du système écrit après la fin du tour (nom de session après /rename) : la session reste finie.
        var transcript = Read(Prompt("Publie", seconds: 0), Assistant("end_turn", 100, seconds: 10), TurnDuration,
            MetaPrompt("The user named this session", seconds: 40, sidechain: false));
        Assert.Equal(SessionState.Finished, transcript.Snapshot().State);
    }

    [Fact]
    public void IdleCompactionAfterTurnEnd_DoesNotRestartTheTurn()
    {
        // Compactage fait par Claude Code pendant que la session est au repos : son résumé n'est pas un nouveau tour.
        var transcript = Read(Prompt("Publie", seconds: 0), Assistant("end_turn", 100, seconds: 10), TurnDuration,
            FakeBackgroundClaude.SummaryLine("Résumé"));
        Assert.Equal(SessionState.Finished, transcript.Snapshot().State);
    }

    [Fact]
    public void LocalCommandAfterTurnEnd_KeepsTheFinishedReply()
    {
        // Rechargement des plugins envoyé par HAICtor après la fin du tour : la réponse reste finie, à son heure.
        var transcript = Read(Prompt("Publie", seconds: 0), Assistant("end_turn", 100, seconds: 10), TurnDuration,
            Prompt("<local-command-caveat>Caveat</local-command-caveat>", seconds: 40),
            Prompt("<command-name>/reload-plugins</command-name>\n<command-args></command-args>", seconds: 40));
        var snapshot = transcript.Snapshot();
        Assert.Equal((SessionState.Finished, Start.AddSeconds(10)), (snapshot.State, snapshot.StateAt));

        // Commande locale sans réponse finie avant elle : inactive.
        Assert.Equal(SessionState.Idle, Read(Prompt("<command-name>/model</command-name>", seconds: 5)).Snapshot().State);
    }

    [Fact]
    public void NotificationNeverAnswered_DoesNotRestartTheTurn()
    {
        // Fin d'un sous-agent et compte rendu reçus alors que la limite d'utilisation est atteinte : aucune réponse.
        var transcript = Read(Prompt("Lance", seconds: 0), Assistant("end_turn", 100, seconds: 10), TurnDuration,
            Prompt("<task-notification>\n<task-id>abc</task-id>\n<status>completed</status>\n</task-notification>", seconds: 40),
            QueueOperation("enqueue", "<agent-message from=\"abc\">\nCompte rendu</agent-message>", seconds: 50));
        Assert.Equal(SessionState.Finished, transcript.Snapshot().State);

        // Claude y répond : le tour démarre.
        transcript.Apply(Assistant("tool_use", 100, seconds: 60, blocks: ToolUse("b1", "Bash", new { command = "x" })));
        Assert.Equal(SessionState.Running, transcript.Snapshot().State);
    }

    [Fact]
    public void Ended_StopsRunningSubagentsAtTheLastState()
    {
        // Session arrêtée pendant un sous-agent : il est montré arrêté, à l'heure de la dernière ligne d'état.
        var transcript = Read(Prompt("Lance", seconds: 0),
            Assistant("tool_use", 100, seconds: 5, blocks: ToolUse("a1", "Agent", new { description = "Revue", prompt = "x" })));
        var ended = transcript.Snapshot().Ended();
        var subagent = Assert.Single(ended.Subagents);
        Assert.Equal((SubagentState.Stopped, Start.AddSeconds(5)), (subagent.State, subagent.EndedAt));
        Assert.Equal(SubagentState.Running, transcript.Snapshot().Subagents[0].State);
    }

    [Fact]
    public void Locator_EncodesFolderAndFindsShortenedOnes()
    {
        Assert.Equal("C--Users-jean-Documents--LOGICIELS-HAICtor", TranscriptLocator.EncodeFolder(@"C:\Users\jean\Documents\+LOGICIELS\HAICtor"));
        Assert.Equal("C--Projets-Sci-rie-2026", TranscriptLocator.EncodeFolder(@"C:\Projets\Scièrie 2026"));

        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        var expected = Path.Combine(temp.Path, "C--Court", TranscriptLocator.FileName(id));
        Assert.Equal(expected, TranscriptLocator.Locate(temp.Path, @"C:\Court", id));

        // Nom raccourci par Claude Code : trouvé dans un autre dossier de projets.
        var shortened = Path.Combine(temp.Path, "C--Long-abc123", TranscriptLocator.FileName(id));
        Directory.CreateDirectory(Path.GetDirectoryName(shortened)!);
        File.WriteAllText(shortened, "");
        Assert.Equal(shortened, TranscriptLocator.Locate(temp.Path, @"C:\Court", id));

        Assert.Equal(Path.Combine(@"D:\Config", "projects"), TranscriptLocator.ProjectsRoot(new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = @"D:\Config" }));
    }

    [Fact]
    public void TailReader_WaitsForCompleteLinesAndRestartsWhenFileShrinks()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "s.jsonl");
        var reader = new TranscriptTailReader(path);
        Assert.Empty(reader.ReadNewLines());

        // Caractère accentué coupé entre deux écritures : rien n'est rendu avant la fin de ligne.
        var bytes = Encoding.UTF8.GetBytes("{\"a\":\"é\"}\r\n{\"b\":");
        File.WriteAllBytes(path, bytes[..7]);
        Assert.Empty(reader.ReadNewLines());
        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            stream.Write(bytes, 7, bytes.Length - 7);
        Assert.Equal(["{\"a\":\"é\"}"], reader.ReadNewLines());
        File.AppendAllText(path, "2}\n");
        Assert.Equal(["{\"b\":2}"], reader.ReadNewLines());
        Assert.False(reader.Restarted);

        File.WriteAllText(path, "{}\n");
        Assert.Equal(["{}"], reader.ReadNewLines());
        Assert.True(reader.Restarted);
    }

    [Fact]
    public void Tail_ReadFromTheMiddleOfACharacter_StillFindsTheLastFields()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "s.jsonl");
        var last = "{\"model\":\"claude-essai\",\"bridgeSessionId\":\"cse_abc\"}\n";
        if (Encoding.UTF8.GetByteCount(last) % 2 == 1)
            last = " " + last;
        var bytes = Encoding.UTF8.GetBytes("{\"x\":\"" + new string('é', 140_000) + "\"}\n" + last);
        // Les 256 Ko lus commencent au second octet d'un "é".
        Assert.Equal(0x80, bytes[^(256 * 1024)] & 0xC0);
        File.WriteAllBytes(path, bytes);

        Assert.Equal(new TranscriptTail("claude-essai", "session_abc"), TranscriptTail.Read(path));
    }

    [Fact]
    public void Transcript_FollowsTurnsContextAndModel()
    {
        var transcript = new SessionTranscript();
        var empty = transcript.Snapshot();
        Assert.Equal((SessionState.Idle, (DateTimeOffset?)null), (empty.State, empty.StateAt));
        Assert.Null(empty.ContextPercent);

        transcript.Apply(Prompt("Bonjour"));
        Assert.Equal(SessionState.Running, transcript.Snapshot().State);

        transcript.Apply(Assistant(null, 40_000, blocks: ToolUse("t1", "Bash", new { command = "dir" })));
        transcript.Apply(Assistant("tool_use", 40_000, blocks: ToolUse("t1", "Bash", new { command = "dir" })));
        Assert.Equal(SessionState.Running, transcript.Snapshot().State);
        transcript.Apply(ToolResult("t1"));
        transcript.Apply("{\"type\":\"assistant\",\"message\":{\"stop_reason\":\"end_tu");
        transcript.Apply(Assistant("end_turn", 50_000));
        var answered = transcript.Snapshot();
        Assert.Equal(SessionState.Finished, answered.State);
        Assert.Equal("claude-opus-5-5", answered.Model);
        Assert.Equal(25.0, answered.ContextPercent);

        // Lignes de sous-agent et messages synthétiques : sans effet.
        transcript.Apply(Prompt("Tâche du sous-agent", sidechain: true));
        transcript.Apply(Assistant("end_turn", 1, model: "<synthetic>"));
        var unchanged = transcript.Snapshot();
        Assert.Equal((answered.State, answered.Model, answered.ContextTokens), (unchanged.State, unchanged.Model, unchanged.ContextTokens));

        // Interruption, commande locale : la main revient à l'utilisateur, sans rien de nouveau à voir.
        transcript.Apply(Prompt("Encore"));
        transcript.Apply(Prompt("[Request interrupted by user]"));
        transcript.Apply(TurnDuration);
        Assert.Equal(SessionState.Idle, transcript.Snapshot().State);

        // Arrêt par un hook (pause de HAICtor) : pas de réponse finale, seule la ligne de durée du tour clôt le tour.
        transcript.Apply(Prompt("Encore"));
        transcript.Apply(Assistant("tool_use", 40_000, blocks: ToolUse("t2", "Read", new { file_path = "a.cs" })));
        transcript.Apply(ToolResult("t2"));
        Assert.Equal(SessionState.Running, transcript.Snapshot().State);
        transcript.Apply(TurnDuration);
        Assert.Equal(SessionState.Finished, transcript.Snapshot().State);

        // Contexte d'un million de jetons : modèle demandé en [1m], ou consommation au-delà de 200 000.
        Assert.Equal(5.0, Read(Assistant("end_turn", 50_000, requestedModel: "opus[1m]")).Snapshot().ContextPercent);
        Assert.Equal(SessionTranscript.LongContextWindow, Read(Assistant("end_turn", 250_000)).Snapshot().ContextWindow);
    }

    [Fact]
    public void Transcript_KeepsLastPermissionModeAndItsTime()
    {
        var transcript = Read(Prompt("Bonjour", seconds: 1, permissionMode: "default"));
        Assert.Equal("default", transcript.Snapshot().PermissionMode);

        transcript.Apply(Prompt("Encore", seconds: 5, permissionMode: "auto"));
        transcript.Apply(Prompt("Sous-agent", seconds: 6, sidechain: true, permissionMode: "plan"));
        transcript.Apply(Prompt("Sans mode", seconds: 7));
        var snapshot = transcript.Snapshot();
        Assert.Equal("auto", snapshot.PermissionMode);
        Assert.Equal(Start.AddSeconds(5), snapshot.PermissionModeAt);

        transcript.Reset();
        Assert.Null(transcript.Snapshot().PermissionMode);
    }

    [Fact]
    public void Transcript_WaitsDuringQuestions()
    {
        var transcript = Read(
            Prompt("Choisis"),
            Assistant("tool_use", 1000, blocks: ToolUse("q1", "AskUserQuestion", new { questions = Array.Empty<object>() })));
        Assert.Equal(SessionState.WaitingForInput, transcript.Snapshot().State);
        transcript.Apply(ToolResult("q1", new { answers = new { } }));
        Assert.Equal(SessionState.Running, transcript.Snapshot().State);
    }

    [Fact]
    public void Transcript_TracksBackgroundCommands_AndTheirEndDoesNotStartATurn()
    {
        var transcript = Read(
            Prompt("Lance le serveur"),
            Assistant("tool_use", 1000, seconds: 1, blocks: ToolUse("b1", "Bash", new { command = "serve", run_in_background = true })),
            ToolResult("b1", new { backgroundTaskId = "bg1", stdout = "" }, seconds: 2),
            Assistant("end_turn", 1000, seconds: 3));
        var finished = transcript.Snapshot();
        Assert.Equal(SessionState.Finished, finished.State);
        Assert.True(finished.HasBackgroundWorkSince(Start));
        // Lancée avant le démarrage de HAICtor (reprise) : sa fin n'a jamais été écrite, elle ne compte pas.
        Assert.False(finished.HasBackgroundWorkSince(Start.AddSeconds(10)));

        // Fin de la commande pendant que Claude ne fait rien : l'état ne change pas tant qu'aucun tour ne démarre.
        transcript.Apply(Notification("bg1", "killed", 60));
        var stopped = transcript.Snapshot();
        Assert.Equal((SessionState.Finished, Start.AddSeconds(3)), (stopped.State, stopped.StateAt));
        Assert.False(stopped.HasBackgroundWorkSince(Start));
    }

    [Fact]
    public void Transcript_BackgroundCommandStoppedByTaskStop_EndsWithoutNotification()
    {
        var transcript = Read(
            Prompt("Surveille la construction"),
            Assistant("tool_use", 1000, seconds: 1, blocks: ToolUse("b1", "Bash", new { command = "gh run watch", run_in_background = true })),
            ToolResult("b1", new { backgroundTaskId = "bg1", stdout = "" }, seconds: 2),
            Assistant("end_turn", 1000, seconds: 3),
            Prompt("Arrête d'attendre", seconds: 60),
            Assistant("tool_use", 1000, seconds: 61, blocks: ToolUse("s1", "TaskStop", new { task_id = "bg1" })),
            ToolResult("s1", new { message = "Successfully stopped task: bg1", task_id = "bg1", task_type = "local_bash" }, seconds: 62),
            Assistant("end_turn", 1000, seconds: 63));
        var finished = transcript.Snapshot();
        Assert.Equal(SessionState.Finished, finished.State);
        Assert.False(finished.HasBackgroundWorkSince(Start));
    }

    [Fact]
    public void Transcript_TracksSubagentsAndTasks()
    {
        var transcript = Read(
            Prompt("Lance"),
            Assistant("tool_use", 1000, seconds: 1, blocks:
            [
                ToolUse("a1", "Agent", new { description = "Analyse en fond", prompt = "p", run_in_background = true }),
                ToolUse("a2", "Agent", new { description = "Analyse directe", prompt = "p" }),
                ToolUse("w1", "TodoWrite", new { todos = new[] { new { content = "Lire", status = "completed", activeForm = "Lecture" }, new { content = "Écrire", status = "in_progress", activeForm = "Écriture" } } }),
            ]),
            ToolResult("a1", new { agentId = "abc", status = "async_launched", isAsync = true }, seconds: 2),
            ToolResult("a2", new { agentId = "def", status = "completed" }, seconds: 30),
            ToolResult("w1", seconds: 30));

        var running = transcript.Snapshot();
        Assert.Equal(["Analyse en fond", "Analyse directe"], running.Subagents.Select(s => s.Description));
        var background = running.Subagents[0];
        Assert.Equal(("abc", SubagentState.Running), (background.AgentId, background.State));
        Assert.Equal(TimeSpan.FromSeconds(9), background.Elapsed(Start.AddSeconds(10)));
        Assert.Equal((SubagentState.Completed, TimeSpan.FromSeconds(29)), (running.Subagents[1].State, running.Subagents[1].Elapsed(DateTimeOffset.MaxValue)));
        Assert.Equal([TranscriptTaskStatus.Completed, TranscriptTaskStatus.InProgress], running.Tasks.Select(t => t.Status));

        transcript.Apply(Notification("abc", "failed", 60));
        transcript.Apply(Assistant("tool_use", 1000, blocks: ToolUse("c1", "TaskCreate", new { subject = "Tester", description = "d" })));
        transcript.Apply(ToolResult("c1", text: "Task #7 created successfully: Tester"));
        transcript.Apply(Assistant("tool_use", 1000, blocks: ToolUse("u1", "TaskUpdate", new { taskId = "7", status = "in_progress" })));
        transcript.Apply(Assistant("tool_use", 1000, blocks: ToolUse("u2", "TaskUpdate", new { taskId = "1", status = "deleted" })));

        var ended = transcript.Snapshot();
        Assert.Equal((SubagentState.Failed, TimeSpan.FromSeconds(59)), (ended.Subagents[0].State, ended.Subagents[0].Elapsed(DateTimeOffset.MaxValue)));
        Assert.Equal([("2", TranscriptTaskStatus.InProgress), ("7", TranscriptTaskStatus.InProgress)], ended.Tasks.Select(t => (t.Id, t.Status)));

        // Repris par un message : de nouveau en cours jusqu'à sa notification de fin.
        transcript.Apply(Assistant("tool_use", 1000, blocks: ToolUse("m1", "SendMessage", new { to = "abc", message = "Reprends" })));
        transcript.Apply(ToolResult("m1", new { success = true, resumedAgentId = "abc" }, seconds: 70));
        Assert.Equal((SubagentState.Running, (DateTimeOffset?)null), (transcript.Snapshot().Subagents[0].State, transcript.Snapshot().Subagents[0].EndedAt));
        transcript.Apply(Notification("abc", "completed", 90));
        Assert.Equal(SubagentState.Completed, transcript.Snapshot().Subagents[0].State);
    }

    [Fact]
    public void Monitor_PublishesFirstStateThenFollowsWrites()
    {
        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        using var monitor = new TranscriptMonitor(temp.Path, @"C:\Travail", id, Timeout.InfiniteTimeSpan);
        var snapshots = new System.Collections.Concurrent.BlockingCollection<TranscriptSnapshot>();
        monitor.Changed += (_, snapshot) => snapshots.Add(snapshot);

        // Pas encore de fichier : rien n'a fixé l'état.
        monitor.Refresh();
        Assert.Null(snapshots.Take().StateAt);
        monitor.Refresh();
        Assert.Empty(snapshots);

        // Le dossier existe : le fichier est surveillé, ses écritures suffisent à relire.
        var path = Path.Combine(temp.Path, "C--Travail", TranscriptLocator.FileName(id));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        monitor.Refresh();
        File.WriteAllText(path, Prompt("Bonjour") + "\n");
        Assert.True(snapshots.TryTake(out var started, TimeSpan.FromSeconds(10)));
        Assert.Equal(SessionState.Running, started.State);
        Assert.Equal(path, monitor.TranscriptPath);
    }

    [Fact]
    public void Monitor_FollowsTheFileMovedToAnotherProjectFolder()
    {
        // EnterWorktree : Claude Code déplace le fichier dans le dossier de projets du worktree et continue d'y écrire.
        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        var path = Path.Combine(temp.Path, "C--Travail", TranscriptLocator.FileName(id));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Prompt("Bonjour") + "\n");
        using var monitor = new TranscriptMonitor(temp.Path, @"C:\Travail", id, Timeout.InfiniteTimeSpan);
        var reads = new List<TranscriptLinesRead>();
        monitor.LinesRead += (_, read) => reads.Add(read);
        monitor.Refresh();
        Assert.Single(reads);

        var moved = Path.Combine(temp.Path, "C--Travail--claude-worktrees-essai", TranscriptLocator.FileName(id));
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(path, moved);
        File.AppendAllText(moved, Prompt("Suite") + "\n");
        monitor.Refresh();

        Assert.Equal(moved, monitor.TranscriptPath);
        var read = reads[^1];
        Assert.True(read.Restarted);
        Assert.Equal(2, read.Lines.Count);
    }
}
