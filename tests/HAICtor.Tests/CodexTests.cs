using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>
/// Sessions Codex sur un faux codex app-server en mémoire : fil, tours, autorisations, questions, réglages, jauges, voix
/// (messages relevés avec Codex 0.180.0).
/// </summary>
public sealed class CodexTests : IDisposable
{
    private readonly FakeRpcAgent _server = new();
    private readonly object _gate = new();
    private int _turns;

    public CodexTests()
    {
        _server.Answer("initialize", _ => null);
        _server.Answer("account/read", _ => JsonNode.Parse("""{"account":{"type":"chatgpt","email":"a@b.c","planType":"plus"},"requiresOpenaiAuth":true}"""));
        _server.Answer("thread/start", _ => Opened("t1"));
        _server.Answer("skills/list", _ => JsonNode.Parse("""{"data":[{"skills":[{"name":"revue","description":"Relit","path":"C:/s/SKILL.md","enabled":true},{"name":"off","path":"x","enabled":false}]}]}"""));
        _server.Answer("turn/start", _ =>
        {
            var id = $"u{++_turns}";
            Notify("turn/started", $$$"""{"turn":{"id":"{{{id}}}","status":"inProgress"}}""");
            return JsonNode.Parse($$$"""{"turn":{"id":"{{{id}}}"}}""");
        });
        _server.Answer("turn/interrupt", _ => null);
        _server.Answer("turn/steer", _ => null);
        _server.Answer("thread/settings/update", _ => null);
    }

    public void Dispose()
    {
        ModelCatalog.SetCodex([]);
        _server.Dispose();
    }

    private static JsonNode Opened(string id, string turns = "[]") =>
        JsonNode.Parse($$"""{"thread":{"id":"{{id}}","name":null,"turns":{{turns}}},"model":"gpt-6.3-astra","reasoningEffort":"medium"}""")!;

    private void Notify(string method, string parameters, string thread = "t1")
    {
        var node = JsonNode.Parse(parameters)!.AsObject();
        node["threadId"] = thread;
        _server.Notify(method, node);
    }

    private async Task<CodexAgent> OpenAsync(PermissionMode mode = PermissionMode.Manual, string? thread = null, FakePeer? peer = null)
    {
        var agent = new CodexAgent(_server.Codex(), "C:/projet", new CodexSettings(mode, "", ""), action =>
        {
            lock (_gate)
                action();
        }, peer is null ? null : () => peer);
        await agent.OpenAsync(thread, "1");
        await _server.ReceivedAsync("skills/list");
        return agent;
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var tries = 0; tries < 500 && !condition(); tries++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public async Task Turn_streams_the_reply_and_shows_steps_and_tokens()
    {
        using var agent = await OpenAsync();
        await agent.SendAsync("bonjour");
        Assert.True(agent.IsRunning);
        var turn = await _server.ReceivedAsync("turn/start");
        Assert.Equal("untrusted", (string?)turn["approvalPolicy"]);
        Assert.Equal("user", (string?)turn["approvalsReviewer"]);
        Assert.Equal("readOnly", (string?)turn["sandboxPolicy"]!["type"]);
        Assert.Equal("gpt-6.3-astra", (string?)turn["model"]);

        // Écho du message : écarté, il est déjà affiché.
        Notify("item/completed", $$$"""{"item":{"type":"userMessage","id":"m","clientId":"{{{turn["clientUserMessageId"]}}}","content":[{"type":"text","text":"bonjour"}]}}""");
        Notify("item/started", """{"item":{"type":"commandExecution","id":"c1","command":"\"C:\\W\\powershell.exe\" -Command 'Get-Date'","commandActions":[{"type":"unknown","command":"Get-Date"}],"status":"inProgress"}}""");
        Notify("item/completed", """{"item":{"type":"commandExecution","id":"c1","command":"x","commandActions":[],"aggregatedOutput":"mardi","exitCode":0,"status":"completed"}}""");
        Notify("item/agentMessage/delta", """{"itemId":"a1","delta":"Salut"}""");
        Notify("item/agentMessage/delta", """{"itemId":"a1","delta":" toi"}""");
        await UntilAsync(() => agent.Transcript.LiveReply?.Text == "Salut toi");
        Notify("item/completed", """{"item":{"type":"agentMessage","id":"a1","text":"Salut toi."}}""");
        Notify("turn/plan/updated", """{"plan":[{"step":"Lire","status":"completed"},{"step":"Écrire","status":"inProgress"}]}""");
        Notify("thread/tokenUsage/updated", """{"tokenUsage":{"total":{"totalTokens":900,"outputTokens":120},"last":{"totalTokens":500,"outputTokens":40},"modelContextWindow":1000}}""");
        Notify("turn/completed", """{"turn":{"id":"u1","status":"completed"}}""");
        await UntilAsync(() => !agent.IsRunning);

        Assert.Null(agent.Transcript.LiveReply);
        Assert.Equal([TranscriptEntryKind.Prompt, TranscriptEntryKind.ToolUse, TranscriptEntryKind.ToolResult, TranscriptEntryKind.Text],
            agent.Transcript.TakeReady().Select(entry => entry.Kind));
        Assert.Equal([TranscriptTaskStatus.Completed, TranscriptTaskStatus.InProgress], agent.Transcript.Tasks.Select(task => task.Status));
        Assert.Equal(50, agent.Transcript.Usage!.ContextPercent);
        Assert.Equal(40, agent.Transcript.TurnOutputTokens);
    }

    [Fact]
    public async Task Message_during_a_turn_is_added_to_it_and_stop_interrupts_it()
    {
        using var agent = await OpenAsync();
        await agent.SendAsync("un");
        await agent.SendAsync("deux");
        Assert.Equal("u1", (string?)(await _server.ReceivedAsync("turn/steer"))["expectedTurnId"]);
        await agent.CancelAsync();
        Assert.Equal("u1", (string?)(await _server.ReceivedAsync("turn/interrupt"))["turnId"]);
        Notify("turn/completed", """{"turn":{"id":"u1","status":"interrupted"}}""");
        await UntilAsync(() => !agent.IsRunning);
        Assert.Equal(TranscriptEntries.InterruptedNotice, agent.Transcript.TakeReady()[^1].Title);

        // Tour fini entre-temps : le message en ouvre un autre.
        await agent.SendAsync("trois");
        _server.Fail("turn/steer", -1, "no active turn");
        await agent.SendAsync("quatre");
        Assert.Equal(3, _turns);
    }

    [Fact]
    public async Task Refused_message_ends_the_turn()
    {
        using var agent = await OpenAsync();
        _server.Fail("turn/start", -1, "non");
        await Assert.ThrowsAsync<RpcException>(() => agent.SendAsync("un"));
        Assert.False(agent.IsRunning);
    }

    [Theory]
    [InlineData(PermissionChoice.Allow, "\"accept\"")]
    [InlineData(PermissionChoice.AllowSession, "\"acceptForSession\"")]
    [InlineData(PermissionChoice.AllowAlways, """{"acceptWithExecpolicyAmendment":{"execpolicy_amendment":["git","status"]}}""")]
    [InlineData(PermissionChoice.Deny, "\"decline\"")]
    public async Task Command_approval_is_answered(PermissionChoice choice, string expected)
    {
        using var agent = await OpenAsync();
        var asked = _server.AskAsync("item/commandExecution/requestApproval", JsonNode.Parse(
            """{"threadId":"t1","turnId":"u1","itemId":"c1","command":"powershell.exe -Command 'git status'","reason":"Voir","proposedExecpolicyAmendment":["git","status"]}"""));
        await UntilAsync(() => agent.Permissions.Count == 1);
        var card = agent.Permissions[0];
        Assert.Equal("PowerShell", card.Tool);
        Assert.Contains("git status", card.InputJson);
        Assert.True(card.CanAllowAlways);
        agent.Answer(card, choice);
        Assert.Equal(expected, (await asked)["result"]!["decision"]!.ToJsonString());
        Assert.Empty(agent.Permissions);
    }

    [Fact]
    public async Task File_change_names_its_files_and_falls_with_the_turn()
    {
        using var agent = await OpenAsync();
        await agent.SendAsync("écris");
        Notify("item/started", """{"item":{"type":"fileChange","id":"f1","changes":[{"path":"C:/projet/a.txt","kind":{"type":"add"}},{"path":"C:/projet/b.txt","kind":{"type":"update"}}]}}""");
        var asked = _server.AskAsync("item/fileChange/requestApproval", JsonNode.Parse("""{"threadId":"t1","turnId":"u1","itemId":"f1"}"""));
        await UntilAsync(() => agent.Permissions.Count == 1);
        Assert.Contains("a.txt, C:/projet/b.txt", agent.Permissions[0].InputJson);
        Assert.Equal(["Write", "Edit"], agent.Transcript.TakeReady().Where(entry => entry.Kind == TranscriptEntryKind.ToolUse).Select(entry => entry.Title));
        Notify("turn/completed", """{"turn":{"id":"u1","status":"interrupted"}}""");
        Assert.Equal("cancel", (string?)(await asked)["result"]!["decision"]);
    }

    [Fact]
    public async Task Extra_permissions_are_granted_as_asked()
    {
        using var agent = await OpenAsync();
        var asked = _server.AskAsync("item/permissions/requestApproval", JsonNode.Parse(
            """{"threadId":"t1","turnId":"u1","itemId":"p1","cwd":"C:/","reason":"Réseau","permissions":{"network":{"enabled":true},"fileSystem":null}}"""));
        await UntilAsync(() => agent.Permissions.Count == 1);
        agent.Answer(agent.Permissions[0], PermissionChoice.AllowSession);
        Assert.Equal("""{"permissions":{"network":{"enabled":true}},"scope":"session"}""", (await asked)["result"]!.ToJsonString());
    }

    [Fact]
    public async Task Questions_with_and_without_choices_are_answered()
    {
        using var agent = await OpenAsync(PermissionMode.Plan);
        var asked = _server.AskAsync("item/tool/requestUserInput", JsonNode.Parse(
            """{"threadId":"t1","turnId":"u1","itemId":"q","questions":[{"id":"q1","header":"Format","question":"Quel format ?","options":[{"label":"CSV","description":"x"},{"label":"JSON","description":"y"}]},{"id":"q2","header":"Nom","question":"Quel nom ?","options":null}]}"""));
        await UntilAsync(() => agent.Permissions.Count == 1);
        var request = agent.Permissions[0];
        var card = new ChatQuestionItem(DateTimeOffset.Now, request, QuestionRequest.Read(request.Tool, request.InputJson)!, _ => { }, _ => { }, _ => { });
        card.Questions[0].Options[1].PickCommand.Execute(null);
        card.Questions[1].OtherText = "essai";
        agent.Answer(request, card.Answer);
        Assert.Equal("""{"answers":{"q1":{"answers":["JSON"]},"q2":{"answers":["essai"]}}}""", (await asked)["result"]!.ToJsonString());
        Assert.Equal([new("Format", "JSON"), new("Nom", "essai")], agent.Transcript.TakeReady()[^1].Answers);
    }

    [Theory]
    [InlineData("""{"mode":"form","message":"OK ?","requestedSchema":{"type":"object","properties":{}},"_meta":{"persist":["session","always"]}}""", """{"action":"accept","content":{},"_meta":{"persist":"always"}}""")]
    [InlineData("""{"mode":"url","message":"Va voir","url":"https://exemple.test"}""", """{"action":"accept","content":null,"_meta":null}""")]
    public void Mcp_requests_are_accepted(string parameters, string expected)
    {
        var ask = CodexRequests.Read(new RpcRequest("1", "mcpServer/elicitation/request", Json(parameters)), _ => [])!;
        Assert.Equal(expected, ask.Reply(PermissionChoice.AllowAlways).ToJsonString());
        Assert.Contains("\"decline\"", ask.Reply(PermissionChoice.Deny).ToJsonString());
    }

    [Fact]
    public void Mcp_form_becomes_questions()
    {
        var ask = CodexRequests.Read(new RpcRequest("1", "mcpServer/elicitation/request", Json(
            """{"mode":"form","message":"?","requestedSchema":{"type":"object","required":["n","ok"],"properties":{"n":{"type":"integer","title":"Nombre"},"ok":{"type":"boolean","title":"Sûr"},"libre":{"type":"string"}}}}""")), _ => [])!;
        Assert.Equal(QuestionTools.Ask, ask.Tool.Name);
        var answer = new PermissionAnswer(PermissionChoice.Allow, """{"answers":{"Nombre":"3","Sûr":"Yes"}}""");
        Assert.Equal("""{"n":3,"ok":true}""", ask.Reply(answer)["content"]!.ToJsonString());
    }

    [Theory]
    [InlineData(PermissionMode.Manual, "untrusted", "user", "read-only", "default")]
    [InlineData(PermissionMode.AcceptEdits, "on-request", "user", "workspace-write", "default")]
    [InlineData(PermissionMode.Auto, "on-request", "auto_review", "workspace-write", "default")]
    [InlineData(PermissionMode.Plan, "on-request", "user", "read-only", "plan")]
    public void Modes_are_sent_to_codex(PermissionMode mode, string approval, string reviewer, string sandbox, string collaboration)
    {
        var settings = new CodexSettings(mode, "gpt", "high");
        var thread = settings.ForThread([]);
        var turn = settings.ForTurn([]);
        Assert.Equal((approval, reviewer, sandbox), ((string?)thread["approvalPolicy"], (string?)thread["approvalsReviewer"], (string?)thread["sandbox"]));
        Assert.Equal((approval, reviewer), ((string?)turn["approvalPolicy"], (string?)turn["approvalsReviewer"]));
        Assert.Equal(collaboration, (string?)turn["collaborationMode"]!["mode"]);
        Assert.Equal("high", (string?)turn["effort"]);
    }

    [Fact]
    public async Task Settings_reach_codex_even_without_a_message()
    {
        using var agent = await OpenAsync();
        await agent.ApplyAsync(agent.Settings with { Mode = PermissionMode.Auto });
        Assert.Equal("auto_review", (string?)(await _server.ReceivedAsync("thread/settings/update"))["approvalsReviewer"]);
    }

    [Fact]
    public async Task Resumed_session_gives_its_history_back()
    {
        _server.Answer("thread/resume", _ => Opened("t9", """
            [{"id":"u1","status":"completed","startedAt":1766480000,"items":[
              {"type":"userMessage","id":"m1","content":[{"type":"text","text":"$revue le code"},{"type":"skill","name":"revue","path":"x"}]},
              {"type":"commandExecution","id":"c1","command":"cat a.txt","commandActions":[{"type":"read","path":"C:/a.txt"}],"aggregatedOutput":"","exitCode":1,"status":"failed"},
              {"type":"contextCompaction","id":"k"},
              {"type":"userMessage","id":"m2","content":[{"type":"text","text":"<realtime_delegation>\n <input>Lis &amp; dis</input>\n <transcript_delta>x</transcript_delta>\n</realtime_delegation>"}]},
              {"type":"agentMessage","id":"a1","text":"Fait."}]}]
            """));
        using var agent = await OpenAsync(thread: "t9");
        Assert.Equal("t9", agent.SessionId);
        var entries = agent.Transcript.TakeReady();
        Assert.Equal(["/revue le code", "Lis & dis"], entries.Where(entry => entry.Kind == TranscriptEntryKind.Prompt).Select(entry => entry.Text));
        Assert.Equal("Read", entries.Single(entry => entry.Kind == TranscriptEntryKind.ToolError).Title);
        Assert.Contains(entries, entry => entry.Title == TranscriptEntries.CompactedNotice);
        Assert.Equal("Fait.", entries[^1].Text);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1766480000), entries[0].Time);
    }

    [Fact]
    public async Task Missing_account_asks_to_log_in()
    {
        _server.Answer("account/read", _ => JsonNode.Parse("""{"account":null,"requiresOpenaiAuth":true}"""));
        using var agent = new CodexAgent(_server.Codex(), "C:/", new CodexSettings(PermissionMode.Manual, "", ""), action => action());
        Assert.Equal(CodexClient.AuthRequiredCode, (await Assert.ThrowsAsync<RpcException>(() => agent.OpenAsync(null, "1"))).Code);

        _server.Answer("account/login/start", _ => JsonNode.Parse("""{"loginId":"l","authUrl":"https://exemple.test"}"""));
        string? page = null;
        var login = agent.LoginAsync(url =>
        {
            page = url;
            _server.Notify("account/login/completed", JsonNode.Parse("""{"loginId":"l","success":true}"""));
        });
        await login;
        Assert.Equal("https://exemple.test", page);
    }

    [Fact]
    public async Task Compact_and_skills_are_recognized_in_the_input()
    {
        _server.Answer("thread/compact/start", _ => null);
        using var agent = await OpenAsync();
        await UntilAsync(() => agent.Transcript.Commands.Count > 0);
        Assert.Equal(["compact", "revue"], agent.Transcript.Commands.Select(command => command.Name));
        await agent.SendAsync("/compact");
        await _server.ReceivedAsync("thread/compact/start");
        await agent.SendAsync("/revue vite");
        var input = (await _server.ReceivedAsync("turn/start"))["input"]!;
        Assert.Equal("$revue vite", (string?)input[0]!["text"]);
        Assert.Equal("skill", (string?)input[1]!["type"]);
    }

    [Fact]
    public async Task Summary_is_asked_on_a_disposable_copy()
    {
        ModelCatalog.SetCodex([new("gpt-6.3-astra", "GPT-6.3", ["low"], true), new("gpt-6-luna", "GPT-6 luna", ["low"], false)]);
        _server.Answer("thread/fork", _ => Opened("copie"));
        _server.Answer("thread/unsubscribe", _ => null);
        using var agent = await OpenAsync();
        _server.Answer("turn/start", _ =>
        {
            Notify("item/completed", """{"item":{"type":"agentMessage","id":"a","text":"DONE: x\nLEFT: y"}}""", "copie");
            Notify("turn/completed", """{"turn":{"id":"z","status":"completed"}}""", "copie");
            return JsonNode.Parse("""{"turn":{"id":"z"}}""");
        });
        Assert.Equal("DONE: x\nLEFT: y", await agent.AskOnCopyAsync("résume"));
        var fork = await _server.ReceivedAsync("thread/fork");
        Assert.True((bool)fork["ephemeral"]!);
        Assert.Equal("gpt-6-luna", (string?)fork["model"]);
        Assert.Empty(agent.Transcript.TakeReady());
        await _server.ReceivedAsync("thread/unsubscribe");
    }

    [Fact]
    public void Gauges_are_the_consumed_percentage()
    {
        var usage = CodexPlanUsage.Read(Json("""
            {"rateLimits":{"primary":{"usedPercent":22,"windowDurationMins":300,"resetsAt":1766480000},
             "secondary":{"usedPercent":10,"windowDurationMins":10080,"resetsAt":1766990000},
             "individualLimit":{"remainingPercent":70,"resetsAt":1766990000}}}
            """))!;
        Assert.Equal((22, 10, 30), (usage.FiveHours!.UsedPercent, usage.Week!.UsedPercent, usage.Spending!.UsedPercent));
        Assert.Null(CodexPlanUsage.Read(Json("""{"rateLimits":{"primary":null}}""")));
    }

    [Theory]
    [InlineData("\"C:\\\\W\\\\pwsh.exe\" -NoProfile -Command 'Write ''a'''", "Write 'a'")]
    [InlineData("bash -lc \"ls -l\"", "ls -l")]
    [InlineData("git commit -c x", "git commit -c x")]
    public void Commands_lose_their_shell(string command, string expected) =>
        Assert.Equal(expected, CodexItems.Unwrap(command.Replace("\\\\", "\\")));

    [Fact]
    public async Task Dictation_uses_its_own_thread_and_stops_its_turns()
    {
        using var peer = new FakePeer();
        using var agent = await OpenAsync(peer: peer);
        _server.Answer("thread/start", _ => Opened("voix"));
        _server.Answer("thread/unsubscribe", _ => null);
        _server.Answer("thread/realtime/start", _ =>
        {
            Notify("thread/realtime/sdp", """{"sdp":"réponse"}""", "voix");
            return null;
        });
        _server.Answer("thread/realtime/stop", _ => null);
        var text = "";
        agent.TranscriptionDelta += delta => text += delta;

        Assert.Null(await agent.StartTranscriptionAsync());
        Assert.False(peer.PlaysSound);
        Assert.Equal("réponse", peer.Answer);
        var start = await _server.ReceivedAsync("thread/realtime/start");
        Assert.Equal("offre", (string?)start["transport"]!["sdp"]);
        Notify("thread/realtime/transcript/delta", """{"role":"user","delta":"Ouvre"}""", "voix");
        Notify("thread/realtime/transcript/delta", """{"role":"assistant","delta":"Oui ?"}""", "voix");
        Notify("thread/realtime/transcript/done", """{"role":"user","text":"Ouvre"}""", "voix");
        Notify("turn/started", """{"turn":{"id":"v1"}}""", "voix");
        Assert.Equal("v1", (string?)(await _server.ReceivedAsync("turn/interrupt"))["turnId"]);
        var stopping = agent.StopTranscriptionAsync();
        Notify("thread/realtime/transcript/delta", """{"role":"user","delta":"le fichier"}""", "voix");
        Notify("thread/realtime/transcript/done", """{"role":"user","text":"le fichier"}""", "voix");
        await stopping;

        Assert.True(peer.IsMuted);
        Assert.True(peer.IsDisposed);
        Assert.Equal("Ouvre le fichier", text);
        Assert.Empty(agent.Transcript.TakeReady());
        Assert.False(agent.IsRunning);
    }

    [Fact]
    public async Task Conversation_runs_on_the_session_and_fills_the_thread()
    {
        using var peer = new FakePeer();
        using var agent = await OpenAsync(peer: peer);
        _server.Answer("thread/realtime/start", _ =>
        {
            Notify("thread/realtime/sdp", """{"sdp":"réponse"}""");
            return null;
        });
        _server.Answer("thread/realtime/stop", _ => null);
        await agent.Conversation.StartAsync();
        Assert.True(agent.Conversation.IsListening);
        Assert.True(peer.PlaysSound);
        Assert.Equal("t1", (string?)(await _server.ReceivedAsync("thread/realtime/start"))["threadId"]);

        Notify("thread/realtime/transcript/done", """{"role":"user","text":"Lis le fichier"}""");
        Notify("turn/started", """{"turn":{"id":"v1"}}""");
        Notify("item/completed", """{"item":{"type":"userMessage","id":"m","content":[{"type":"text","text":"<realtime_delegation><input>Lis</input></realtime_delegation>"}]}}""");
        Notify("thread/realtime/transcript/delta", """{"role":"assistant","delta":"Je regarde"}""");
        await UntilAsync(() => agent.Transcript.LiveReply?.Text == "Je regarde");
        Assert.True(agent.IsRunning);
        Notify("thread/realtime/transcript/done", """{"role":"assistant","text":"Je regarde."}""");
        await UntilAsync(() => agent.Transcript.LiveReply is null);
        Assert.Equal(["Lis le fichier", "Je regarde."], agent.Transcript.TakeReady().Select(entry => entry.Text));

        await agent.Conversation.StopAsync();
        Assert.False(agent.Conversation.IsActive);
        Assert.True(peer.IsDisposed);
        await _server.ReceivedAsync("thread/realtime/stop");
    }

    [Fact]
    public async Task Failed_conversation_says_why()
    {
        using var peer = new FakePeer { Refusal = "micro refusé" };
        using var agent = await OpenAsync(peer: peer);
        string? error = null;
        agent.Conversation.Failed += message => error = message;
        await agent.Conversation.StartAsync();
        Assert.Equal("micro refusé", error);
        Assert.False(agent.Conversation.IsActive);
        Assert.True(peer.IsDisposed);
    }

    [Fact]
    public void Codex_models_join_the_single_list()
    {
        ModelCatalog.SetCodex([new("gpt-6.3-astra", "GPT-6.3 Astra", ["low", "high", "ultra"], true)]);
        Assert.Equal(SessionProvider.Codex, ModelCatalog.ProviderOf("gpt-6.3-astra"));
        Assert.Contains(ModelCatalog.Models, model => model is { Value: "gpt-6.3-astra", Group: ModelCatalog.CodexGroup });
        Assert.Equal(["Low", "High", "Ultra"], ModelCatalog.EffortsFor("gpt-6.3-astra").Select(effort => effort.Label));
        Assert.Equal("ultra", ModelCatalog.NearestEffort("max", "gpt-6.3-astra"));
    }

    /// <summary>Micro et liaison simulés.</summary>
    internal sealed class FakePeer : IVoicePeer
    {
        public bool PlaysSound { get; private set; }

        public void PlaySound(bool on) => PlaysSound = on;

        public string? Answer { get; private set; }

        public bool IsMuted { get; private set; }

        public bool IsDisposed { get; private set; }

        public string? Refusal { get; init; }

        public event Action<string>? Failed;

        public Task<string> OpenAsync(bool playsSound)
        {
            PlaysSound = playsSound;
            return Refusal is null ? Task.FromResult("offre") : Task.FromException<string>(new IOException(Refusal));
        }

        public Task ConnectAsync(string answer)
        {
            Answer = answer;
            return Task.CompletedTask;
        }

        public void Mute() => IsMuted = true;

        public void Fail(string message) => Failed?.Invoke(message);

        public void Dispose() => IsDisposed = true;
    }
}
