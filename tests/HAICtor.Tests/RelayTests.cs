using System.Diagnostics;
using System.Text;
using HAICtor.Core.Activity;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;

namespace HAICtor.Tests;

/// <summary>Entrées JSON synthétiques de Claude Code (barre d'état, hooks).</summary>
internal static class RelayInputs
{
    public const string Status = """
        {"session_id":"s","model":{"id":"claude-opus-4-7","display_name":"Opus 4.7"},
         "context_window":{"used_percentage":45.4},
         "rate_limits":{"five_hour":{"used_percentage":23.4,"resets_at":1763050000},"seven_day":{"used_percentage":61.5,"resets_at":1763400000}}}
        """;

    public static string Hook(string name, string? tool = null, string? type = null, string? source = null, string? agent = null,
        string session = "s")
    {
        var fields = new List<string> { $"\"session_id\":\"{session}\"", "\"transcript_path\":\"t\"", $"\"hook_event_name\":\"{name}\"" };
        if (tool is not null)
            fields.Add($"\"tool_name\":\"{tool}\",\"tool_input\":{{\"command\":\"ls\"}}");
        if (type is not null)
            fields.Add($"\"notification_type\":\"{type}\",\"message\":\"m\"");
        if (source is not null)
            fields.Add($"\"source\":\"{source}\"");
        if (agent is not null)
            fields.Add($"\"agent_id\":\"{agent}\"");
        return "{" + string.Join(",", fields) + "}";
    }

    /// <summary>Paramètres d'AskUserQuestion : une question à choix simple, la première option recommandée.</summary>
    public const string Questions = """{"questions":[{"question":"Quelle base de données ?","header":"Base","multiSelect":false,"options":[{"label":"SQLite (Recommended)","description":"Un fichier, rien à installer."},{"label":"PostgreSQL","description":"Serveur à part."}]}]}""";

    public const string Suggestions ="""[{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"ls"}],"behavior":"allow","destination":"localSettings"}]""";

    /// <summary>Hook PermissionRequest d'un outil (commande Bash par défaut), avec ou sans règles proposées.</summary>
    public static string Permission(string tool = "Bash", bool suggestions = true, string input = """{"command":"ls"}""") =>
        $$"""{"session_id":"s","hook_event_name":"PermissionRequest","tool_name":"{{tool}}","tool_input":{{input}}{{(suggestions ? $",\"permission_suggestions\":{Suggestions}" : "")}}}""";
}

public class RelayPermissionTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 13, 8, 30, 15, TimeSpan.Zero);

    [Fact]
    public void ReadsTheRequestAndRoundTrips()
    {
        var request = RelayPermission.FromHookInput(RelayInputs.Permission(), "id1", At, 42)!;

        Assert.Equal("Bash", request.Tool);
        Assert.Equal("""{"command":"ls"}""", request.InputJson);
        Assert.True(request.CanAllowAlways);
        Assert.Equal(request, RelayPermission.FromJson(request.ToJson()));
    }

    [Fact]
    public void QuestionsAreRequestsToo()
    {
        var request = RelayPermission.FromHookInput(RelayInputs.Permission("AskUserQuestion", false, RelayInputs.Questions), "id", At, 1)!;

        Assert.Equal("AskUserQuestion", request.Tool);
        Assert.Contains("PostgreSQL", request.InputJson);
        Assert.NotNull(RelayPermission.FromHookInput(RelayInputs.Permission("ExitPlanMode", false, """{"plan":"# Plan"}"""), "id", At, 1));
    }

    [Fact]
    public void OtherHooksAreNotRequests() =>
        Assert.Null(RelayPermission.FromHookInput(RelayInputs.Hook("PreToolUse", tool: "Bash"), "id", At, 1));

    [Fact]
    public void WithoutSuggestionsAllowAlwaysIsNotOffered() =>
        Assert.False(RelayPermission.FromHookInput(RelayInputs.Permission(suggestions: false), "id", At, 1)!.CanAllowAlways);

    [Theory]
    [InlineData(PermissionChoice.Allow, "\"behavior\":\"allow\"", "updatedPermissions")]
    [InlineData(PermissionChoice.AllowAlways, "\"updatedPermissions\":[{\"type\":\"addRules\"", "\"destination\":\"session\"")]
    [InlineData(PermissionChoice.AllowSession, "\"behavior\":\"allow\",\"destination\":\"session\"}]", "localSettings")]
    [InlineData(PermissionChoice.Deny, "\"behavior\":\"deny\"", "updatedPermissions")]
    public void HookOutputGivesTheDecision(PermissionChoice choice, string expected, string absent)
    {
        var output = RelayPermission.FromHookInput(RelayInputs.Permission(), "id", At, 1)!.HookOutput(choice);

        Assert.Contains("\"hookEventName\":\"PermissionRequest\"", output);
        Assert.Contains(expected, output);
        Assert.DoesNotContain(absent, output);
        Assert.Equal(choice, RelayPermission.ReadAnswer(RelayPermission.AnswerJson(choice))!.Choice);
    }

    [Fact]
    public void HookOutputCompletesTheInputSetsTheModeOrExplainsTheRefusal()
    {
        var request = RelayPermission.FromHookInput(RelayInputs.Permission("AskUserQuestion", false, RelayInputs.Questions), "id", At, 1)!;
        PermissionAnswer[] answers =
        [
            new(PermissionChoice.Allow, """{"answers":{"Q ?":"A"}}"""),
            new(PermissionChoice.Allow, Mode: "acceptEdits"),
            new(PermissionChoice.Deny, Message: "Revoir l'étape 2", Interrupt: true),
        ];

        Assert.Contains(""" "behavior":"allow","updatedInput":{"answers":{"Q ?":"A"}}}""".Trim(), request.HookOutput(answers[0]));
        Assert.Contains(""" "updatedPermissions":[{"type":"setMode","mode":"acceptEdits","destination":"session"}]""".Trim(),
            request.HookOutput(answers[1]));
        Assert.Contains("\"interrupt\":true", request.HookOutput(answers[2]));
        Assert.Contains("Revoir l", request.HookOutput(answers[2]));
        Assert.Contains("\"interrupt\":false", request.HookOutput(PermissionChoice.Deny));
        foreach (var answer in answers)
            Assert.Equal(answer, RelayPermission.ReadAnswer(RelayPermission.AnswerJson(answer)));
    }

    [Fact]
    public void OnlyRequestFilesAreRequests()
    {
        Assert.True(RelayPermission.IsRequestFileName("permission-abc.json"));
        Assert.False(RelayPermission.IsRequestFileName("permission-abc.answer.json"));
        Assert.False(RelayPermission.IsRequestFileName("status.json"));
    }
}

public class StatusLineDataTests
{
    [Fact]
    public void ReadsModelContextAndLimits()
    {
        var data = StatusLineData.Parse(RelayInputs.Status)!;

        Assert.Equal("Opus 4.7", data.Model);
        Assert.Equal(45.4, data.ContextPercent);
        Assert.Equal(new UsageWindow(23.4, DateTimeOffset.FromUnixTimeSeconds(1763050000)), data.FiveHour);
        Assert.Equal(new UsageWindow(61.5, DateTimeOffset.FromUnixTimeSeconds(1763400000)), data.SevenDay);
        Assert.Equal("Opus 4.7 | ctx 45% | 5h 23%", data.Text());
    }

    [Fact]
    public void MissingValuesAreLeftOut()
    {
        var data = StatusLineData.Parse("""{"model":{"id":"claude-sonnet"},"context_window":{"used_percentage":null}}""")!;

        Assert.Equal("claude-sonnet", data.Model);
        Assert.Null(data.ContextPercent);
        Assert.Null(data.FiveHour);
        Assert.Null(data.SevenDay);
        Assert.Equal("claude-sonnet", data.Text());
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("[1,2]")]
    public void InvalidInputGivesNothing(string json) => Assert.Null(StatusLineData.Parse(json));
}

public class RelayEventTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 13, 8, 30, 15, 123, TimeSpan.Zero);

    [Fact]
    public void KeepsOnlyUsefulFieldsAndRoundTrips()
    {
        var record = RelayEvent.FromHookInput(RelayInputs.Hook("PreToolUse", tool: "Bash", agent: "a1"), At)!;

        Assert.Equal(new RelayEvent(At, "PreToolUse", Tool: "Bash", Agent: "a1"), record);
        Assert.DoesNotContain("command", record.ToLine());
        Assert.DoesNotContain("\n", record.ToLine());
        Assert.Equal(record, RelayEvent.FromLine(record.ToLine()));
    }

    [Fact]
    public void ReadsNotificationTypeAndSource()
    {
        Assert.Equal("permission_prompt", RelayEvent.FromHookInput(RelayInputs.Hook("Notification", type: "permission_prompt"), At)!.Type);
        Assert.Equal("compact", RelayEvent.FromHookInput(RelayInputs.Hook("SessionStart", source: "compact"), At)!.Source);
        // Identifiant de session gardé pour SessionStart seulement (nouveau fichier .jsonl après un /clear).
        var start = RelayEvent.FromHookInput(RelayInputs.Hook("SessionStart", source: "clear"), At)!;
        Assert.Equal("s", start.Session);
        Assert.Equal(start, RelayEvent.FromLine(start.ToLine()));
    }

    [Theory]
    [InlineData("{\"session_id\":\"s\"}")]
    [InlineData("pas du json")]
    [InlineData("{\"event\":\"Stop\"}")]
    public void InvalidLinesGiveNothing(string line)
    {
        Assert.Null(RelayEvent.FromHookInput(line, At));
        Assert.Null(RelayEvent.FromLine(line));
    }
}

/// <summary>HAICtor.Relay.exe lancé comme Claude Code le lance : entrée JSON sur l'entrée standard, variables de session.</summary>
public class RelayProcessTests
{
    private static readonly string Executable = Path.Combine(AppContext.BaseDirectory, RelayFiles.ExecutableName);

    private static (string Output, int ExitCode) Run(string root, string? session, string command, string input)
    {
        using var process = Start(root, session, command, input);
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(10_000));
        return (output, process.ExitCode);
    }

    private static Process Start(string root, string? session, string command, string input)
    {
        var start = new ProcessStartInfo(Executable, command)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.Environment[RelayFiles.RootVariable] = root;
        start.Environment[RelayFiles.SessionVariable] = session;
        var process = Process.Start(start)!;
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        return process;
    }

    /// <summary>Lance une demande d'autorisation, attend son fichier, y répond comme HAICtor, rend la sortie du relais.</summary>
    private static string Permission(string root, string session, Action<PermissionRequests, RelayPermission> respond, string? input = null)
    {
        using var process = Start(root, session, RelayFiles.HookCommand, input ?? RelayInputs.Permission());
        var output = process.StandardOutput.ReadToEndAsync();
        var requests = new PermissionRequests(Path.Combine(root, session));
        var clock = Stopwatch.StartNew();
        IReadOnlyList<RelayPermission> pending = [];
        while (pending.Count == 0 && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(50);
            pending = requests.Read();
        }
        var request = Assert.Single(pending);
        Assert.Equal(process.Id, request.ProcessId);
        respond(requests, request);
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
        Assert.Empty(Directory.GetFiles(requests.Folder, RelayPermission.FilePrefix + "*"));
        return output.Result;
    }

    [Fact]
    public void PermissionWaitsForTheAnswerGivenInHaictor()
    {
        using var temp = new TempDirectory();
        var session = RelayFiles.Key(Guid.NewGuid());

        var output = Permission(temp.Path, session, (requests, request) => requests.Answer(request, PermissionChoice.AllowAlways));

        Assert.Contains("\"behavior\":\"allow\"", output);
        Assert.Contains("\"updatedPermissions\"", output);
    }

    [Fact]
    public void ReleasedPermissionGivesNoDecision()
    {
        using var temp = new TempDirectory();
        var session = RelayFiles.Key(Guid.NewGuid());

        var output = Permission(temp.Path, session, (requests, request) => requests.Release(request));

        Assert.Equal("", output);
    }

    [Fact]
    public void QuestionWaitsForTheAnswersGivenInHaictor()
    {
        using var temp = new TempDirectory();
        var session = RelayFiles.Key(Guid.NewGuid());

        var output = Permission(temp.Path, session,
            (requests, request) => requests.Answer(request, new PermissionAnswer(PermissionChoice.Allow, """{"answers":{"Q ?":"A"}}""")),
            RelayInputs.Permission(QuestionTools.Ask, false, RelayInputs.Questions));

        Assert.Contains(""" "updatedInput":{"answers":{"Q ?":"A"}}""".Trim(), output);
    }

    [Fact]
    public void RequestsOfAStoppedRelayAreDropped()
    {
        using var temp = new TempDirectory();
        var requests = new PermissionRequests(temp.Path);
        var stopped = RelayPermission.FromHookInput(RelayInputs.Permission(), "old", DateTimeOffset.UtcNow, int.MaxValue - 1)!;
        var running = RelayPermission.FromHookInput(RelayInputs.Permission(), "new", DateTimeOffset.UtcNow, Environment.ProcessId)!;
        File.WriteAllText(RelayPermission.RequestFile(temp.Path, stopped.Id), stopped.ToJson());
        File.WriteAllText(RelayPermission.RequestFile(temp.Path, running.Id), running.ToJson());

        Assert.Equal([running], requests.Read());
        Assert.False(File.Exists(RelayPermission.RequestFile(temp.Path, stopped.Id)));

        requests.Clear();
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void StatusWritesTheInputAndPrintsTheLine()
    {
        using var temp = new TempDirectory();
        var session = RelayFiles.Key(Guid.NewGuid());

        var (output, exitCode) = Run(temp.Path, session, RelayFiles.StatusCommand, RelayInputs.Status);

        Assert.Equal(0, exitCode);
        Assert.Equal("Opus 4.7 | ctx 45% | 5h 23%", output);
        var written = File.ReadAllText(Path.Combine(temp.Path, session, RelayFiles.StatusFileName));
        Assert.Equal(RelayInputs.Status, written);
        Assert.Single(Directory.GetFiles(Path.Combine(temp.Path, session)));
    }

    [Fact]
    public void HooksAppendOneLineEach()
    {
        using var temp = new TempDirectory();
        var session = RelayFiles.Key(Guid.NewGuid());

        Run(temp.Path, session, RelayFiles.HookCommand, RelayInputs.Hook("UserPromptSubmit"));
        var (output, _) = Run(temp.Path, session, RelayFiles.HookCommand, RelayInputs.Hook("PreToolUse", tool: "AskUserQuestion"));

        var events = File.ReadAllLines(Path.Combine(temp.Path, session, RelayFiles.EventsFileName)).Select(RelayEvent.FromLine).ToList();
        Assert.Equal(["UserPromptSubmit", "PreToolUse"], events.Select(e => e!.Event));
        Assert.Equal("AskUserQuestion", events[1]!.Tool);
        Assert.Equal("", output);
        Assert.Single(Directory.GetFiles(Path.Combine(temp.Path, session)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("..\\..\\ailleurs")]
    public void WithoutAValidSessionNothingIsWritten(string? session)
    {
        using var temp = new TempDirectory();

        var (output, exitCode) = Run(temp.Path, session, RelayFiles.StatusCommand, RelayInputs.Status);

        Assert.Equal(0, exitCode);
        Assert.Equal("Opus 4.7 | ctx 45% | 5h 23%", output);
        Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
    }
}
