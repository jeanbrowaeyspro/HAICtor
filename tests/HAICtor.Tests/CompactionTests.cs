using System.Text.Json;
using HAICtor.Core.Compaction;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>Compactage en arrière-plan, avec un faux Claude Code : le vrai n'est jamais lancé.</summary>
public sealed class CompactionTests : IDisposable
{
    private static readonly Guid SessionId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly BackgroundClaudeResult Failure = FakeBackgroundClaude.Failure;

    private string TranscriptPath => Path.Combine(_temp.Path, $"{SessionId:D}.jsonl");

    private CompactionSource Source => new(TranscriptPath, SessionId, _temp.Path, new Dictionary<string, string> { ["HAICTOR_ESSAI"] = "1" }, "opus");

    /// <summary>Session au repos : la bascule peut se faire dès que le résumé est prêt.</summary>
    private bool _idle = true;

    private BackgroundCompaction Create(FakeBackgroundClaude claude, AutoCompactSettings? settings = null) =>
        new(claude, () => File.Exists(TranscriptPath) ? Source : null, () => settings ?? AutoCompactSettings.Disabled, () => _idle);

    private void WriteTranscript(params string[] lines) => File.WriteAllText(TranscriptPath, string.Join("\n", lines) + "\n");

    /// <summary>Copie à côté du fichier de la session, qui est ici dans le dossier de travail.</summary>
    private static string CopyPath(BackgroundClaudeRequest request) =>
        Path.Combine(request.WorkingDirectory, FakeBackgroundClaude.CopyId(request) + ".jsonl");

    private static string SummaryLine(string text) => FakeBackgroundClaude.SummaryLine(text);

    [Fact]
    public async Task Compact_OnCopy_ThenResumePromptHasSummaryAndLaterExchanges()
    {
        WriteTranscript(TranscriptLines.Prompt($"Session {SessionId:D}"), TranscriptLines.Assistant("end_turn", 1000));
        string? copied = null;
        var claude = new FakeBackgroundClaude((request, _) =>
        {
            var copy = CopyPath(request);
            copied = File.ReadAllText(copy);
            File.AppendAllText(copy, SummaryLine("Résumé de la session") + "\n");
            // La session continue pendant le compactage.
            File.AppendAllText(TranscriptPath, string.Join("\n",
                TranscriptLines.Prompt("Ajoute un test"),
                TranscriptLines.MetaPrompt("rappel"),
                TranscriptLines.Prompt("<command-name>/model</command-name>"),
                TranscriptLines.Assistant("tool_use", 1000, blocks: [TranscriptLines.Thinking("..."), TranscriptLines.TextBlock("Test ajouté.")]),
                TranscriptLines.ToolResult("t1"),
                TranscriptLines.Prompt("en cours d'écriture")));
            return Task.FromResult(new BackgroundClaudeResult(0, "", ""));
        });
        using var compaction = Create(claude);
        CompactionSwitch? switched = null;
        compaction.SwitchRequested += (_, compacted) => switched = compacted;
        _idle = false;

        await compaction.StartAsync();

        // Tour en cours : la bascule attend, sans bandeau, bouton Compacter grisé.
        Assert.Equal(CompactionState.Ready, compaction.State);
        Assert.True(compaction.IsBusy);
        Assert.False(compaction.IsBannerVisible);
        Assert.Null(switched);
        var request = Assert.Single(claude.Requests);
        var copyId = Path.GetFileNameWithoutExtension(CopyPath(request));
        Assert.Equal(["-p", "/compact", "--resume", copyId, "--model", "opus"], request.Arguments);
        Assert.Equal(_temp.Path, request.WorkingDirectory);
        Assert.Equal("1", request.Environment["HAICTOR_ESSAI"]);
        Assert.Contains(copyId, copied);
        Assert.DoesNotContain(SessionId.ToString("D"), copied);
        Assert.False(File.Exists(CopyPath(request)), "la copie doit être supprimée");

        // Tour en cours ou commande : le message reste dans la session en cours.
        Assert.False(compaction.TrySwitch("Et maintenant ?"));
        _idle = true;
        Assert.False(compaction.TrySwitch("/model sonnet"));
        Assert.Equal(CompactionState.Ready, compaction.State);

        // Session au repos : la bascule écrit le résumé dans la session, le message tapé dans HAICtor part ensuite.
        Assert.True(compaction.TrySwitch("Et maintenant ?"));
        Assert.Equal(CompactionState.Idle, compaction.State);
        Assert.Equal(new CompactionSwitch(
            "This conversation continues an earlier session. Summary of that session:\n\nRésumé de la session\n\n" +
            "Exchanges made while the summary was being prepared:\n\nUser: Ajoute un test\n\nClaude: Test ajouté.",
            "Et maintenant ?"), switched);
    }

    /// <summary>
    /// Bouton Compacter, résumé prêt : grisé seulement pendant le résumé, puis il fait la bascule sans message, à la
    /// fin du tour en cours s'il y en a un.
    /// </summary>
    [Fact]
    public async Task CompactButton_WhenReady_SwitchesWithoutMessage_AtEndOfTurn()
    {
        WriteTranscript(TranscriptLines.Prompt($"Session {SessionId:D}"), TranscriptLines.Assistant("end_turn", 1000));
        var gate = new TaskCompletionSource();
        var claude = new FakeBackgroundClaude(async (request, _) =>
        {
            await gate.Task;
            File.AppendAllText(CopyPath(request), SummaryLine("Résumé") + "\n");
            return new BackgroundClaudeResult(0, "", "");
        });
        using var compaction = Create(claude);
        var controls = new SessionControls(new NullConsole(), new SessionOptions()) { Compaction = compaction };
        CompactionSwitch? switched = null;
        compaction.SwitchRequested += (_, compacted) => switched = compacted;
        _idle = false;

        var running = compaction.StartAsync();
        Assert.False(controls.CanCompact);
        Assert.Equal(HAICtor.Core.Model.SessionState.Running, controls.CompactionDot);
        gate.SetResult();
        await running;

        Assert.True(controls.CanCompact);
        Assert.Equal(HAICtor.Core.Model.SessionState.Finished, controls.CompactionDot);
        controls.CompactCommand.Execute(null);
        Assert.Null(switched);
        Assert.False(controls.CanCompact);
        Assert.True(compaction.IsSwitchRequested);

        _idle = true;
        compaction.SwitchIfRequested();
        Assert.Equal(new CompactionSwitch("This conversation continues an earlier session. Summary of that session:\n\nRésumé", null), switched);
        Assert.Equal(CompactionState.Idle, compaction.State);
        Assert.True(controls.CanCompact);
        Assert.Null(controls.CompactionDot);
    }

    private sealed class NullConsole : ISessionConsole
    {
        public Task SendTextAsync(string text, bool submit) => Task.CompletedTask;
    }

    /// <summary>
    /// Compactage écrit dans le .jsonl, comme /compact : coupure rattachée à la dernière ligne de la conversation
    /// (sous-agents exclus), résumé rattaché à la coupure, champs de session repris, contexte d'avant, dernière ligne
    /// incomplète retirée ; relu comme un résumé de /compact.
    /// </summary>
    [Fact]
    public void CompactionLines_AppendBoundaryAndSummary_LikeCompact()
    {
        string Line(object value) => JsonSerializer.Serialize(value);
        File.WriteAllText(TranscriptPath, string.Join("\n",
            Line(new { type = "user", uuid = "u1", parentUuid = (string?)null, sessionId = "s1", cwd = "C:\\Chantier", version = "2.1.334",
                gitBranch = "main", userType = "external", entrypoint = "cli", timestamp = "2026-12-02T10:00:00.000Z",
                message = new { role = "user", content = "Bonjour" } }),
            Line(new { type = "assistant", uuid = "a1", parentUuid = "u1", sessionId = "s1", cwd = "C:\\Chantier", version = "2.1.334",
                timestamp = "2026-12-02T10:00:01.000Z", message = new { role = "assistant", model = "claude-opus-5-5",
                    content = new[] { new { type = "text", text = "Salut" } },
                    usage = new { input_tokens = 10, cache_read_input_tokens = 1000, cache_creation_input_tokens = 200 } } }),
            Line(new { type = "assistant", uuid = "x1", isSidechain = true, sessionId = "s1",
                message = new { role = "assistant", usage = new { input_tokens = 99 } } }))
            + "\n{\"type\":\"user\",\"uuid\":\"coup");

        CompactionLines.Append(TranscriptPath, "Résumé \"cité\"");

        var lines = File.ReadAllText(TranscriptPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        using var boundary = JsonDocument.Parse(lines[3]);
        using var summary = JsonDocument.Parse(lines[4]);
        var b = boundary.RootElement;
        var s = summary.RootElement;
        Assert.Equal(JsonValueKind.Null, b.GetProperty("parentUuid").ValueKind);
        Assert.Equal("a1", b.GetProperty("logicalParentUuid").GetString());
        Assert.Equal(("system", "compact_boundary"), (b.GetProperty("type").GetString(), b.GetProperty("subtype").GetString()));
        Assert.Equal(1210, b.GetProperty("compactMetadata").GetProperty("preTokens").GetInt64());
        Assert.Equal(("s1", "C:\\Chantier", "2.1.334"),
            (b.GetProperty("sessionId").GetString(), b.GetProperty("cwd").GetString(), b.GetProperty("version").GetString()));
        Assert.Equal(b.GetProperty("uuid").GetString(), s.GetProperty("parentUuid").GetString());
        Assert.True(s.GetProperty("isCompactSummary").GetBoolean());
        Assert.Equal("Résumé \"cité\"", s.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("s1", s.GetProperty("sessionId").GetString());
        Assert.Contains("Résumé", lines[4]);
        Assert.EndsWith("\n", File.ReadAllText(TranscriptPath));

        var entry = Assert.Single(TranscriptEntries.ReadFile(TranscriptPath), e => e.Kind == TranscriptEntryKind.Summary);
        Assert.Equal(TranscriptEntries.CompactedNotice, entry.Title);
        Assert.Equal("Résumé \"cité\"", entry.Text);
    }

    /// <summary>Message identifié par son uuid, comme Claude Code l'écrit.</summary>
    private static string Message(string uuid, string type, string text) =>
        JsonSerializer.Serialize(new { type, uuid, message = new { role = type, content = new[] { new { type = "text", text } } } });

    /// <summary>
    /// Format actuel de /compact : la coupure désigne les derniers messages gardés tels quels, et le résumé cite
    /// le fichier de la copie comme historique complet.
    /// </summary>
    [Fact]
    public async Task CompactSummary_CitesTheSessionFile_AndKeptExchangesFollowIt()
    {
        WriteTranscript(Message("u1", "user", "Ancienne demande"), Message("a1", "assistant", "Ancienne réponse"),
            Message("u2", "user", "Dernière demande"), Message("a2", "assistant", "Dernière réponse"));
        var claude = new FakeBackgroundClaude((request, _) =>
        {
            var copy = CopyPath(request);
            var boundary = JsonSerializer.Serialize(new
            {
                type = "system",
                subtype = "compact_boundary",
                compactMetadata = new { preservedMessages = new { uuids = new[] { "u2", "a2" } } },
            });
            File.AppendAllText(copy, boundary + "\n" + SummaryLine($"Résumé. Historique complet : {copy}") + "\n");
            return Task.FromResult(new BackgroundClaudeResult(0, "", ""));
        });
        using var compaction = Create(claude);
        CompactionSwitch? switched = null;
        compaction.SwitchRequested += (_, compacted) => switched = compacted;

        // Session au repos : le résumé prêt attend le prochain message, sans couper la session.
        await compaction.StartAsync();
        Assert.Null(switched);
        Assert.True(compaction.TrySwitch("Suite"));

        Assert.Equal(new CompactionSwitch(
            "This conversation continues an earlier session. Summary of that session:\n\n" +
            $"Résumé. Historique complet : {TranscriptPath}\n\n" +
            "Most recent exchanges before the summary, kept as they were:\n\nUser: Dernière demande\n\nClaude: Dernière réponse",
            "Suite"), switched);
    }

    [Fact]
    public async Task SummaryIsDropped_WhenClaudeCodeCompactedTheSessionMeanwhile()
    {
        WriteTranscript(TranscriptLines.Prompt("Bonjour"));
        var boundary = JsonSerializer.Serialize(new { type = "system", subtype = "compact_boundary" });
        var claude = new FakeBackgroundClaude((request, _) =>
        {
            File.AppendAllText(CopyPath(request), SummaryLine("Résumé") + "\n");
            return Task.FromResult(new BackgroundClaudeResult(0, "", ""));
        });
        using var compaction = Create(claude);
        CompactionSwitch? switched = null;
        compaction.SwitchRequested += (_, compacted) => switched = compacted;

        // Compactage de Claude Code après le résumé prêt : la bascule est abandonnée au message suivant.
        await compaction.StartAsync();
        Assert.Equal(CompactionState.Ready, compaction.State);
        File.AppendAllText(TranscriptPath, boundary + "\n");
        Assert.False(compaction.TrySwitch("Suite"));
        Assert.Equal(CompactionState.Idle, compaction.State);
        Assert.Null(switched);

        // Compactage de Claude Code pendant la préparation du résumé : il n'est jamais proposé.
        using var during = Create(new FakeBackgroundClaude((request, _) =>
        {
            File.AppendAllText(CopyPath(request), SummaryLine("Résumé") + "\n");
            File.AppendAllText(TranscriptPath, boundary + "\n");
            return Task.FromResult(new BackgroundClaudeResult(0, "", ""));
        }));
        await during.StartAsync();
        Assert.Equal(CompactionState.Idle, during.State);
        Assert.False(during.IsBannerVisible);
    }

    [Fact]
    public async Task WithoutCompactSummary_AsksForSummary_ThenFailureIsShownUntilDismissed()
    {
        WriteTranscript(TranscriptLines.Prompt("Bonjour"));
        var claude = new FakeBackgroundClaude((request, _) => Task.FromResult(request.Arguments[1] == "/compact"
            ? new BackgroundClaudeResult(0, "", "")
            : new BackgroundClaudeResult(0, "  Résumé demandé  \n", "")));
        using var compaction = Create(claude);
        _idle = false;

        await compaction.StartAsync();

        Assert.Equal(CompactionState.Ready, compaction.State);
        Assert.EndsWith("\n\nRésumé demandé", compaction.BuildSummary());
        Assert.Equal(["-p", BackgroundCompaction.SummaryRequest, "--output-format", "text", "--resume"], claude.Requests[1].Arguments.Take(5));

        using var failing = Create(new FakeBackgroundClaude((_, _) => Task.FromResult(Failure)));
        await failing.StartAsync();
        Assert.Equal(CompactionState.Failed, failing.State);
        using var crashing = Create(new FakeBackgroundClaude((_, _) => throw new InvalidOperationException("panne")));
        await crashing.StartAsync();
        Assert.Equal(CompactionState.Failed, crashing.State);
        Assert.True(failing.IsBannerVisible);
        Assert.Equal("The summary could not be prepared: boom", failing.Message);
        failing.DismissCommand.Execute(null);
        Assert.False(failing.IsBannerVisible);

        File.Delete(TranscriptPath);
        await failing.StartAsync();
        Assert.Equal("The summary could not be prepared: The session history was not found.", failing.Message);
    }

    [Fact]
    public async Task Running_HidesTheBannerAndGreysTheButton_DisposeDeletesTheCopy()
    {
        WriteTranscript(TranscriptLines.Prompt("Bonjour"));
        string? copy = null;
        var claude = new FakeBackgroundClaude(async (request, token) =>
        {
            copy = CopyPath(request);
            await Task.Delay(Timeout.Infinite, token);
            return Failure;
        });
        var compaction = Create(claude);
        var controls = new SessionControls(new RecordingConsole(), new SessionOptions()) { Compaction = compaction };
        Assert.True(controls.CanCompact);

        var run = compaction.StartAsync();
        Assert.Equal(CompactionState.Running, compaction.State);
        Assert.False(compaction.IsBannerVisible);
        Assert.False(controls.CanCompact);
        compaction.Dispose();
        await run;

        Assert.False(File.Exists(copy));
    }

    [Fact]
    public async Task Threshold_StartsOncePerCrossing_AndCompactButtonUsesIt()
    {
        WriteTranscript(TranscriptLines.Prompt("Bonjour"));
        var claude = new FakeBackgroundClaude((_, _) => Task.FromResult(Failure));
        var settings = new AutoCompactSettings(true, 70);
        using var compaction = new BackgroundCompaction(claude, () => Source, () => settings, () => true);
        var console = new RecordingConsole();
        var controls = new SessionControls(console, new SessionOptions()) { Compaction = compaction };

        compaction.OnContextPercent(50);
        Assert.Empty(claude.Requests);
        compaction.OnContextPercent(72);
        await compaction.Completion;
        Assert.Equal(2, claude.Requests.Count);

        // Échec écarté, contexte toujours au-dessus du seuil : pas de nouveau départ.
        compaction.DismissCommand.Execute(null);
        compaction.OnContextPercent(80);
        Assert.Equal(2, claude.Requests.Count);

        // Redescendu sous le seuil (compactage fait), puis remonté : nouveau départ.
        compaction.OnContextPercent(20);
        compaction.OnContextPercent(75);
        await compaction.Completion;
        Assert.Equal(4, claude.Requests.Count);

        settings = AutoCompactSettings.Disabled;
        compaction.DismissCommand.Execute(null);
        compaction.OnContextPercent(10);
        compaction.OnContextPercent(90);
        Assert.Equal(4, claude.Requests.Count);

        controls.CompactCommand.Execute(null);
        await compaction.Completion;
        Assert.Equal(6, claude.Requests.Count);
        await controls.Sending;
        Assert.Empty(console.Sent);
    }
}
