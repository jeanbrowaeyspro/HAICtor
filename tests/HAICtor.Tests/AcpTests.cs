using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using HAICtor.Core.Chat;
using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>
/// Client ACP (Mistral Vibe) : liaison JSON-RPC avec un faux agent, conversion des session/update en éléments du fil
/// (messages relevés lors des essais avec Vibe 3.2.2), modes d'approbation, quota lu dans /usage.
/// </summary>
[Collection(nameof(ModelCatalog))]
public class AcpTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Request_gets_its_result_and_errors_become_exceptions()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject { ["protocolVersion"] = 1, ["authMethods"] = new JsonArray(new JsonObject { ["id"] = "browser-auth" }) });
        agent.Fail("session/new", -32000, "Sign in to Mistral to continue.");
        using var client = agent.Client();

        await client.InitializeAsync("HAICtor", "1.0").WaitAsync(Timeout);
        var error = await Assert.ThrowsAsync<RpcException>(() => client.NewSessionAsync("C:\\Projet").WaitAsync(Timeout));

        Assert.Equal(["browser-auth"], client.AuthMethods);
        Assert.Equal(AcpClient.AuthRequiredCode, error.Code);
        Assert.Equal("Sign in to Mistral to continue.", error.Message);
    }

    [Fact]
    public async Task New_session_reads_modes_model_and_thinking()
    {
        using var agent = new FakeAgent();
        agent.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        using var client = agent.Client();

        var session = await client.NewSessionAsync("C:\\Projet").WaitAsync(Timeout);

        Assert.Equal("addced4d", session.SessionId);
        Assert.Equal("accept-edits", session.Option("mode")!.Current);
        Assert.Equal(["ask", "accept-edits", "auto-approve"], session.Option("mode")!.Choices.Select(choice => choice.Value));
        Assert.Equal("Mistral Large 4", session.Option("model")!.Choices.Single().Name);
        Assert.Equal("thought_level", session.Option("thinking")!.Category);
        var sent = agent.Received("session/new");
        Assert.Equal("C:\\Projet", sent["cwd"]!.GetValue<string>());
        Assert.Empty(sent["mcpServers"]!.AsArray());
    }

    [Fact]
    public async Task Permission_request_is_answered_with_the_chosen_option_or_cancelled()
    {
        using var agent = new FakeAgent();
        using var client = agent.Client();
        AcpPermissionRequest? asked = null;
        client.PermissionHandler = request =>
        {
            asked = request;
            return Task.FromResult<string?>(request.Options.First(option => option.Kind == "allow_once").OptionId);
        };

        var answer = await agent.AskAsync("session/request_permission", JsonNode.Parse(PermissionRequest)).WaitAsync(Timeout);
        client.PermissionHandler = _ => Task.FromResult<string?>(null);
        var cancelled = await agent.AskAsync("session/request_permission", JsonNode.Parse(PermissionRequest)).WaitAsync(Timeout);

        Assert.Equal("effect-9ba7", asked!.ToolCallId);
        Assert.Equal(["allow_once", "allow_always", "allow_always_permanent", "reject_once"], asked.Options.Select(option => option.OptionId));
        Assert.Equal("selected", answer["result"]!["outcome"]!["outcome"]!.GetValue<string>());
        Assert.Equal("allow_once", answer["result"]!["outcome"]!["optionId"]!.GetValue<string>());
        Assert.Equal("cancelled", cancelled["result"]!["outcome"]!["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task Unknown_agent_request_gets_method_not_found()
    {
        using var agent = new FakeAgent();
        using var client = agent.Client();

        var answer = await agent.AskAsync("fs/read_text_file", new JsonObject()).WaitAsync(Timeout);

        Assert.Equal(-32601, answer["error"]!["code"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("\"Refus\"", 0, "Refus")]
    [InlineData("{\"code\":1.5,\"message\":{\"text\":\"x\"}}", 0, "")]
    [InlineData("{\"code\":-32000,\"message\":\"Connexion\"}", -32000, "Connexion")]
    public async Task Malformed_error_still_ends_the_request(string error, int code, string message)
    {
        using var agent = new FakeAgent();
        using var client = agent.Client();

        var asked = client.NewSessionAsync("C:\\Projet");
        agent.Send("{\"jsonrpc\":\"2.0\",\"id\":1.5,\"result\":{}}");
        agent.Send("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":12}");
        agent.Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":" + error + "}");
        var refused = await Assert.ThrowsAsync<RpcException>(() => asked.WaitAsync(Timeout));

        Assert.Equal(code, refused.Code);
        Assert.Equal(message, refused.Message);
    }

    [Fact]
    public async Task Failing_subscriber_does_not_stop_the_reading()
    {
        using var agent = new FakeAgent();
        using var connection = agent.Connection();
        connection.Notification += (_, _) => throw new InvalidOperationException("abonné en échec");
        connection.RequestHandler = (_, _) => throw new InvalidOperationException("gestionnaire en échec");
        agent.Answer("initialize", _ => new JsonObject { ["protocolVersion"] = 1 });
        connection.Start().Forget();

        agent.Notify("session/update", new JsonObject());
        var answer = await agent.AskAsync("session/request_permission", new JsonObject()).WaitAsync(Timeout);
        var result = await connection.RequestAsync("initialize", null).WaitAsync(Timeout);

        Assert.Equal(-32603, answer["error"]!["code"]!.GetValue<int>());
        Assert.Equal(1, result.GetProperty("protocolVersion").GetInt32());
    }

    [Fact]
    public async Task Pending_request_fails_when_the_agent_stops()
    {
        using var agent = new FakeAgent();
        using var client = agent.Client();

        var prompt = client.PromptAsync("s1", [new AcpTextPart("Bonjour")]);
        agent.Stop();

        await Assert.ThrowsAsync<IOException>(() => prompt.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Prompt_sends_text_image_and_file()
    {
        using var agent = new FakeAgent();
        agent.Answer("session/prompt", _ => new JsonObject { ["stopReason"] = "end_turn" });
        using var client = agent.Client();

        var stop = await client.PromptAsync("s1", [new AcpTextPart("Regarde"), new AcpImagePart("image/png", [1, 2, 3]),
            new AcpFilePart("C:\\essai\\joint.txt", "Code : 42")]).WaitAsync(Timeout);

        Assert.Equal("end_turn", stop);
        var prompt = agent.Received("session/prompt")["prompt"]!.AsArray();
        Assert.Equal(["text", "image", "resource"], prompt.Select(part => part!["type"]!.GetValue<string>()));
        Assert.Equal("AQID", prompt[1]!["data"]!.GetValue<string>());
        Assert.Equal("file:///C:/essai/joint.txt", prompt[2]!["resource"]!["uri"]!.GetValue<string>());
    }

    [Fact]
    public void Chunks_of_one_message_make_one_entry()
    {
        var transcript = new AcpTranscript();
        transcript.AddPrompt("Liste les fichiers");
        transcript.Apply(Update("""{"sessionUpdate":"agent_thought_chunk","messageId":"r1","content":{"type":"text","text":"The user "}}"""));
        transcript.Apply(Update("""{"sessionUpdate":"agent_thought_chunk","messageId":"r1","content":{"type":"text","text":"wants a list."}}"""));
        transcript.Apply(Update("""{"sessionUpdate":"agent_message_chunk","messageId":"a1","content":{"type":"text","text":"Le dossier "}}"""));
        transcript.Apply(Update("""{"sessionUpdate":"agent_message_chunk","messageId":"a1","content":{"type":"text","text":"est vide."}}"""));

        var before = transcript.TakeReady();
        transcript.Flush();
        var after = transcript.TakeReady();

        Assert.Equal([TranscriptEntryKind.Prompt, TranscriptEntryKind.Thinking], before.Select(entry => entry.Kind));
        Assert.Equal("The user wants a list.", before[1].Text);
        Assert.Equal(TranscriptEntryKind.Text, Assert.Single(after).Kind);
        Assert.Equal("Le dossier est vide.", after[0].Text);
    }

    [Fact]
    public void Resume_prompt_of_an_agent_switch_shows_the_summary_then_the_message()
    {
        var transcript = new AcpTranscript();
        transcript.AddPrompt(BackgroundCompaction.ResumePrompt("Résumé de la conversation.", "Et maintenant ?"));
        transcript.Apply(Update("""{"sessionUpdate":"user_message_chunk","content":{"type":"text","text":"Bonjour"}}"""));
        transcript.Flush();

        var entries = transcript.TakeReady();

        Assert.Equal([TranscriptEntryKind.Summary, TranscriptEntryKind.Prompt, TranscriptEntryKind.Prompt], entries.Select(entry => entry.Kind));
        Assert.EndsWith("Résumé de la conversation.", entries[0].Text);
        Assert.Equal("Et maintenant ?", entries[1].Text);
        Assert.Equal("Bonjour", entries[2].Text);
    }

    [Fact]
    public void Vibe_thread_copy_is_read_back_and_a_bad_id_is_ignored()
    {
        var directory = Path.Combine(Path.GetTempPath(), "haictor-vibe-threads-" + Guid.NewGuid());
        try
        {
            var threads = new AgentThreads(directory);
            var entries = new[] { new TranscriptEntry(TranscriptEntryKind.Prompt, DateTimeOffset.Now, null, "Bonjour") };

            threads.Save("abc-123", entries);
            threads.Save("../x", entries);

            Assert.True(threads.Exists("abc-123"));
            Assert.False(threads.Exists("../x"));
            Assert.False(threads.Exists(null));
            Assert.Equal("Bonjour", Assert.Single(threads.Read("abc-123")).Text);
            Assert.Empty(threads.Read("inconnu"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Shell_call_becomes_a_Bash_step_with_its_result()
    {
        var transcript = new AcpTranscript();
        transcript.Apply(Update(ShellCall));
        transcript.Apply(Update(ShellDone));

        var entries = transcript.TakeReady();

        Assert.Equal([TranscriptEntryKind.ToolUse, TranscriptEntryKind.ToolResult], entries.Select(entry => entry.Kind));
        Assert.Equal("Bash", entries[0].Title);
        Assert.Equal("ls -la", entries[0].Summary);
        Assert.Equal("effect-ac89", entries[1].ToolUseId);
        Assert.Equal("bonjour.txt\n", entries[1].Text);
    }

    [Fact]
    public void Write_call_becomes_a_Write_step_on_its_file()
    {
        var transcript = new AcpTranscript();
        transcript.Apply(Update(WriteCall));

        var call = transcript.TakeReady()[0];

        Assert.Equal("Write", call.Title);
        Assert.Equal("C:\\travail\\bonjour.txt", JsonNode.Parse(call.Input!)!["file_path"]!.GetValue<string>());
    }

    [Fact]
    public void Failed_call_gives_an_error_once()
    {
        var transcript = new AcpTranscript();
        transcript.Apply(Update(ShellCall));
        var failed = ShellDone.Replace("\"completed\"", "\"failed\"");
        transcript.Apply(Update(failed));
        transcript.Apply(Update(failed));

        var entries = transcript.TakeReady();

        Assert.Equal([TranscriptEntryKind.ToolUse, TranscriptEntryKind.ToolError], entries.Select(entry => entry.Kind));
    }

    [Fact]
    public void Replayed_prompt_shows_attachments()
    {
        using var temp = new TempDirectory();
        var transcript = new AcpTranscript(imageDirectory: Path.Combine(temp.Path, "images"));
        transcript.Apply(Update("""{"sessionUpdate":"user_message_chunk","messageId":"u1","content":{"type":"text","text":"Quelle couleur ?"}}"""));
        transcript.Apply(Update("""{"sessionUpdate":"user_message_chunk","messageId":"u1","content":{"type":"image","mimeType":"image/png","data":"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="}}"""));
        transcript.Flush();

        var prompt = Assert.Single(transcript.TakeReady());
        var bubble = new ChatPromptItem(DateTimeOffset.Now, prompt.Text);

        Assert.Equal(TranscriptEntryKind.Prompt, prompt.Kind);
        Assert.Equal("Quelle couleur ?", bubble.Text);
        Assert.True(Assert.Single(bubble.Attachments).HasPreview);

        transcript.Apply(Update("""{"sessionUpdate":"user_message_chunk","messageId":"u2","content":{"type":"image","mimeType":"image/png","data":"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="}}"""));
        transcript.Flush();

        var imageOnly = new ChatPromptItem(DateTimeOffset.Now, Assert.Single(transcript.TakeReady()).Text);
        Assert.False(imageOnly.HasText);
        Assert.True(Assert.Single(imageOnly.Attachments).HasPreview);
    }

    [Fact]
    public void Output_tokens_of_a_turn_exclude_the_turns_before()
    {
        var transcript = new AcpTranscript();
        void Usage(int output) =>
            transcript.Apply(Update($$$"""{"sessionUpdate":"usage_update","used":100,"size":1000,"_meta":{"totalTokens":5000,"completionTokens":{{{output}}}}}"""));

        transcript.BeginTurn();
        Usage(300);
        Assert.Equal(300, transcript.TurnOutputTokens);
        transcript.BeginTurn();
        Assert.Equal(0, transcript.TurnOutputTokens);
        Usage(450);
        Assert.Equal(150, transcript.TurnOutputTokens);
    }

    [Fact]
    public void Usage_title_and_commands_are_kept()
    {
        var transcript = new AcpTranscript();
        var changes = 0;
        transcript.UsageChanged += (_, _) => changes++;
        transcript.Apply(Update("""{"sessionUpdate":"usage_update","used":38392,"size":400000,"_meta":{"totalTokens":76507}}"""));
        transcript.Apply(Update("""{"sessionUpdate":"usage_update","used":38392,"size":400000,"_meta":{"totalTokens":76507}}"""));
        transcript.Apply(Update("""{"sessionUpdate":"session_info_update","title":"Liste les fichiers"}"""));
        transcript.Apply(Update("""{"sessionUpdate":"available_commands_update","availableCommands":[{"name":"compact","description":"Compact"},{"name":"archiveur:archiveur-projet","description":"Skill"}]}"""));

        Assert.Equal(1, changes);
        Assert.Equal(76507, transcript.Usage!.TotalTokens);
        Assert.Equal(9.598, transcript.Usage.ContextPercent!.Value, 3);
        Assert.Equal("Liste les fichiers", transcript.Title);
        Assert.Equal(["compact", "archiveur:archiveur-projet"], transcript.Commands.Select(command => command.Name));
    }

    [Theory]
    [InlineData(PermissionMode.Manual, "ask")]
    [InlineData(PermissionMode.AcceptEdits, "accept-edits")]
    [InlineData(PermissionMode.Auto, "smart-approve")]
    public void Modes_map_to_Vibe(PermissionMode mode, string vibe)
    {
        Assert.Equal(vibe, VibeModes.ToVibe(mode));
        Assert.Equal(mode, VibeModes.FromVibe(vibe));
    }

    [Fact]
    public void Plan_and_auto_approve_have_no_equivalent()
    {
        Assert.Null(VibeModes.ToVibe(PermissionMode.Plan));
        Assert.Null(VibeModes.FromVibe("auto-approve"));
        Assert.Equal([PermissionMode.Manual, PermissionMode.AcceptEdits], VibeModes.Offered(["ask", "accept-edits", "auto-approve"]));
    }

    [Fact]
    public void Mode_not_offered_falls_back_to_ask()
    {
        Assert.Equal("ask", VibeModes.Choose(PermissionMode.Auto, ["ask", "accept-edits", "auto-approve"]));
        Assert.Equal("ask", VibeModes.Choose(PermissionMode.Plan, ["ask", "accept-edits"]));
        Assert.Equal("accept-edits", VibeModes.Choose(PermissionMode.AcceptEdits, ["ask", "accept-edits"]));
        Assert.Null(VibeModes.Choose(PermissionMode.Manual, []));
    }

    [Fact]
    public void Plan_usage_is_read_from_the_usage_command()
    {
        var usage = VibePlanUsage.TryParse("Vibe plan: 12.5% used, resets on 1 Jan 2027.");

        Assert.Equal(12.5, usage!.Percent);
        Assert.Equal(new DateOnly(2027, 1, 1), usage.ResetsOn);
        Assert.Equal(0, VibePlanUsage.TryParse("Vibe plan: 0% used")!.Percent);
        Assert.Null(VibePlanUsage.TryParse("Unknown command: /usage"));
    }

    [Fact]
    public async Task Vibe_agent_shows_the_turn_and_its_reply()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        var runningSeen = false;
        vibe.Changed += (_, _) => runningSeen |= vibe.IsRunning;
        agent.Answer("session/prompt", _ =>
        {
            agent.Notify("session/update", JsonNode.Parse(SessionUpdate("""{"sessionUpdate":"agent_message_chunk","messageId":"a1","content":{"type":"text","text":"Bonjour."}}""")));
            return new JsonObject { ["stopReason"] = "end_turn" };
        });

        await vibe.OpenAsync(null, "2.3.1").WaitAsync(Timeout);
        var stop = await vibe.PromptAsync("Salut").WaitAsync(Timeout);

        Assert.Equal("end_turn", stop);
        Assert.Equal("addced4d", vibe.SessionId);
        Assert.Equal("accept-edits", vibe.Options.Single(option => option.Id == VibeModes.ConfigId).Current);
        Assert.True(runningSeen);
        Assert.False(vibe.IsRunning);
        var entries = vibe.Transcript.TakeReady();
        Assert.Equal([TranscriptEntryKind.Prompt, TranscriptEntryKind.Text], entries.Select(entry => entry.Kind));
        Assert.Equal("Bonjour.", entries[1].Text);
        Assert.Equal("Salut", agent.Received("session/prompt")["prompt"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Model_chosen_during_a_turn_is_kept_and_sent_at_the_next_pause()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => SessionWithModels("addced4d", "mistral-large", "mistral-small"));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        var sent = new List<string>();
        agent.Answer("session/set_config_option", parameters =>
        {
            sent.Add(parameters!["value"]!.GetValue<string>());
            return SessionWithModels(parameters["sessionId"]!.GetValue<string>(), "mistral-small", "mistral-large");
        });
        // Agent occupé : sa réponse au message ne part qu'à l'ouverture de la porte.
        using var gate = new ManualResetEventSlim();
        agent.Answer("session/prompt", _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return new JsonObject { ["stopReason"] = "end_turn" };
        });
        await vibe.OpenAsync(null, "2.9.5").WaitAsync(Timeout);

        // Tour en cours : le choix est gardé, l'appel rend sans rien envoyer (sinon il attendrait la réponse
        // que l'agent occupé ne donne pas).
        var turn = vibe.PromptAsync("Salut");
        Assert.True(vibe.IsRunning);
        await vibe.SetOptionAsync(VibeAgent.ModelConfigId, "mistral-small").WaitAsync(Timeout);
        Assert.Empty(sent);

        // Pause : le choix part, et la réponse de Vibe fait foi.
        // Le tour ne rend qu'une fois le choix envoyé.
        gate.Set();
        await turn.WaitAsync(Timeout);
        Assert.Equal(["mistral-small"], sent);
        Assert.Equal("mistral-small", vibe.Options.Single(option => option.Id == VibeAgent.ModelConfigId).Current);
    }

    [Fact]
    public async Task Message_queued_during_a_turn_leaves_after_the_model_chosen_during_that_turn()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => SessionWithModels("addced4d", "mistral-large", "mistral-small"));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        var calls = new List<string>();
        agent.Answer("session/set_config_option", parameters =>
        {
            lock (calls)
                calls.Add("model " + parameters!["value"]!.GetValue<string>());
            return SessionWithModels(parameters!["sessionId"]!.GetValue<string>(), "mistral-small", "mistral-large");
        });
        using var gate = new ManualResetEventSlim();
        agent.Answer("session/prompt", parameters =>
        {
            lock (calls)
                calls.Add("prompt " + parameters!["prompt"]![0]!["text"]!.GetValue<string>());
            gate.Wait(TimeSpan.FromSeconds(30));
            return new JsonObject { ["stopReason"] = "end_turn" };
        });
        await vibe.OpenAsync(null, "2.9.6").WaitAsync(Timeout);

        var first = vibe.PromptAsync("Un");
        await vibe.SetOptionAsync(VibeAgent.ModelConfigId, "mistral-small").WaitAsync(Timeout);
        var second = vibe.PromptAsync("Deux");
        gate.Set();
        await first.WaitAsync(Timeout);
        await second.WaitAsync(Timeout);

        Assert.Equal(["prompt Un", "model mistral-small", "prompt Deux"], calls);
    }

    [Fact]
    public async Task Model_chosen_back_to_the_current_one_during_a_turn_sends_nothing_at_the_pause()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => SessionWithModels("addced4d", "mistral-large", "mistral-small"));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        var sent = new List<string>();
        agent.Answer("session/set_config_option", parameters =>
        {
            sent.Add(parameters!["value"]!.GetValue<string>());
            return SessionWithModels(parameters["sessionId"]!.GetValue<string>(), "mistral-large", "mistral-small");
        });
        using var gate = new ManualResetEventSlim();
        agent.Answer("session/prompt", _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return new JsonObject { ["stopReason"] = "end_turn" };
        });
        await vibe.OpenAsync(null, "2.9.5").WaitAsync(Timeout);

        var turn = vibe.PromptAsync("Salut");
        Assert.True(vibe.IsRunning);
        await vibe.SetOptionAsync(VibeAgent.ModelConfigId, "mistral-small").WaitAsync(Timeout);
        // Retour au modèle en vigueur pendant le tour : le choix en attente est annulé.
        await vibe.SetOptionAsync(VibeAgent.ModelConfigId, "mistral-large").WaitAsync(Timeout);

        // Le tour ne rend qu'après la pause : rien n'est parti.
        gate.Set();
        await turn.WaitAsync(Timeout);
        Assert.Empty(sent);
        Assert.Equal("mistral-large", vibe.Options.Single(option => option.Id == VibeAgent.ModelConfigId).Current);
    }

    [Fact]
    public async Task Settings_chosen_during_a_turn_are_sent_at_the_pause_model_first()
    {
        const string session = """
            {"sessionId":"addced4d","configOptions":[
            {"currentValue":"accept-edits","options":[{"value":"ask","name":"Ask"},{"value":"accept-edits","name":"Accept Edits"},{"value":"smart-approve","name":"Smart Approve"}],"id":"mode","category":"mode"},
            {"currentValue":"mistral-large","options":[{"value":"mistral-large","name":"Large"},{"value":"mistral-small","name":"Small"}],"id":"model","category":"model"},
            {"currentValue":"high","options":[{"value":"low","name":"Low"},{"value":"high","name":"High"}],"id":"thinking","category":"thought_level"}]}
            """;
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => JsonNode.Parse(session));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        var sent = new List<(string ConfigId, string Value)>();
        var currents = new Dictionary<string, string> { ["mode"] = "accept-edits", ["model"] = "mistral-large", ["thinking"] = "high" };
        agent.Answer("session/set_config_option", parameters =>
        {
            var configId = parameters!["configId"]!.GetValue<string>();
            var value = parameters["value"]!.GetValue<string>();
            sent.Add((configId, value));
            currents[configId] = value;
            var result = JsonNode.Parse(session)!.AsObject();
            foreach (var option in result["configOptions"]!.AsArray())
                option!["currentValue"] = currents[option["id"]!.GetValue<string>()];
            return result;
        });
        using var gate = new ManualResetEventSlim();
        agent.Answer("session/prompt", _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return new JsonObject { ["stopReason"] = "end_turn" };
        });
        await vibe.OpenAsync(null, "2.9.5").WaitAsync(Timeout);

        // Tour en cours : modèle, mode et réflexion choisis, rien ne part pendant le travail.
        var turn = vibe.PromptAsync("Salut");
        Assert.True(vibe.IsRunning);
        await vibe.SetOptionAsync(VibeAgent.ModelConfigId, "mistral-small").WaitAsync(Timeout);
        await vibe.SetOptionAsync(VibeModes.ConfigId, "ask").WaitAsync(Timeout);
        await vibe.SetOptionAsync(VibeAgent.ThinkingConfigId, "low").WaitAsync(Timeout);
        Assert.Empty(sent);

        // Pause : les trois partent, le modèle d'abord (la réflexion en dépend), et la réponse de Vibe fait foi.
        gate.Set();
        await turn.WaitAsync(Timeout);
        Assert.Equal("model", sent[0].ConfigId);
        Assert.Equal([("mode", "ask"), ("model", "mistral-small"), ("thinking", "low")], sent.Order());
        Assert.Equal("mistral-small", vibe.Options.Single(option => option.Id == VibeAgent.ModelConfigId).Current);
        Assert.Equal("ask", vibe.Options.Single(option => option.Id == VibeModes.ConfigId).Current);
        Assert.Equal("low", vibe.Options.Single(option => option.Id == VibeAgent.ThinkingConfigId).Current);
    }

    [Fact]
    public async Task Vibe_agent_knows_its_session_id_when_open_returns_even_with_a_deferred_post()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        // Comme le fil de l'interface : l'action postée s'exécute plus tard, sur un autre fil.
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet",
            action => Task.Delay(50).ContinueWith(_ => { lock (agent) action(); }));

        await vibe.OpenAsync(null, "2.9.3").WaitAsync(Timeout);

        Assert.Equal("addced4d", vibe.SessionId);
    }

    [Fact]
    public async Task Vibe_agent_reads_the_plan_quota_without_touching_the_thread()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        agent.Answer("session/prompt", _ =>
        {
            agent.Notify("session/update", JsonNode.Parse(SessionUpdate("""{"sessionUpdate":"agent_message_chunk","messageId":"u1","content":{"type":"text","text":"Vibe plan: 12% used, resets on 1 Jan 2027."}}""")));
            return new JsonObject { ["stopReason"] = "end_turn" };
        });

        await vibe.OpenAsync(null, "2.3.1").WaitAsync(Timeout);
        var usage = await vibe.RefreshPlanUsageAsync().WaitAsync(Timeout);

        Assert.Equal(12, usage!.Percent);
        Assert.Equal(new DateOnly(2027, 1, 1), vibe.PlanUsage!.ResetsOn);
        Assert.Empty(vibe.Transcript.TakeReady());
        Assert.Equal("/usage", agent.Received("session/prompt")["prompt"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Suggestion_uses_the_startup_catalog_not_the_temporary_choices()
    {
        ModelCatalog.SetMistral([
            new AcpChoice("mistral-large", "Large"),
            new AcpChoice("mistral-mini", "Mini"),
        ]);
        try
        {
            using var agent = new FakeAgent();
            agent.Answer("initialize", _ => new JsonObject());
            var openings = 0;
            agent.Answer("session/new", _ =>
            {
                openings++;
                return openings == 1 ? SessionWithModels("current", "mistral-large")
                    : openings == 2 ? SessionWithModels("temporary-1", "mistral-large", "mistral-flash", "mistral-mini")
                    : SessionWithModels("temporary-2", "mistral-large", "mistral-small", "mistral-mini");
            });
            var models = new List<string>();
            agent.Answer("session/set_config_option", parameters =>
            {
                models.Add(parameters!["value"]!.GetValue<string>());
                return SessionWithModels(parameters["sessionId"]!.GetValue<string>(), "mistral-large", "mistral-flash", "mistral-small", "mistral-mini");
            });
            agent.Answer("session/prompt", parameters =>
            {
                var id = parameters!["sessionId"]!.GetValue<string>();
                agent.Notify("session/update", JsonNode.Parse(SessionUpdate("""{"sessionUpdate":"agent_message_chunk","messageId":"s1","content":{"type":"text","text":"Lance les tests"}}""").Replace("addced4d", id)));
                return new JsonObject { ["stopReason"] = "end_turn" };
            });
            var deleted = new List<string>();
            agent.Answer("session/delete", parameters =>
            {
                deleted.Add(parameters!["sessionId"]!.GetValue<string>());
                return new JsonObject();
            });
            using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
            await vibe.OpenAsync(null, "2.8.0").WaitAsync(Timeout);

            Assert.Equal("Lance les tests", await vibe.SuggestAsync("Demande").WaitAsync(Timeout));
            Assert.Equal("Lance les tests", await vibe.SuggestAsync("Demande").WaitAsync(Timeout));

            Assert.Equal(["mistral-mini", "mistral-mini"], models);
            Assert.Equal(["temporary-1", "temporary-2"], deleted);
            Assert.Equal("current", vibe.SessionId);
            Assert.Equal("mistral-large", vibe.Options.Single(option => option.Id == VibeAgent.ModelConfigId).Current);
            Assert.Empty(vibe.Transcript.TakeReady());

            ModelCatalog.SetMistral([]);
            Assert.Null(await vibe.SuggestAsync("Demande").WaitAsync(Timeout));
            Assert.Equal(3, openings);
        }
        finally
        {
            ModelCatalog.SetMistral([]);
        }
    }

    [Fact]
    public async Task Vibe_agent_turns_a_permission_request_into_a_chat_card()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        await vibe.OpenAsync(null, "2.3.1").WaitAsync(Timeout);
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vibe.Changed += (_, _) =>
        {
            if (vibe.Permissions.Count > 0)
                shown.TrySetResult();
        };

        agent.Notify("session/update", JsonNode.Parse(SessionUpdate(ShellCall.Replace("effect-ac89", "effect-9ba7"))));
        var answer = agent.AskAsync("session/request_permission", JsonNode.Parse(PermissionRequest.Replace("\"s1\"", "\"addced4d\"")));
        await shown.Task.WaitAsync(Timeout);
        var card = Assert.Single(vibe.Permissions);
        vibe.Answer(card, HAICtor.Core.Relay.PermissionChoice.AllowSession);
        var reply = await answer.WaitAsync(Timeout);

        Assert.Equal("Bash", card.Tool);
        Assert.Contains("ls -la", card.InputJson);
        Assert.True(card.CanAllowAlways);
        Assert.Equal("allow_always", reply["result"]!["outcome"]!["optionId"]!.GetValue<string>());
        Assert.Empty(vibe.Permissions);
    }

    [Fact]
    public async Task Vibe_agent_refuses_a_permission_from_another_session_without_a_card()
    {
        using var agent = new FakeAgent();
        agent.Answer("initialize", _ => new JsonObject());
        agent.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        using var vibe = new VibeAgent(agent.Client(), "C:\\Projet", action => { lock (agent) action(); });
        await vibe.OpenAsync(null, "2.9.6").WaitAsync(Timeout);

        // Session temporaire d'une suggestion : la demande ne devient pas une carte de la session en cours.
        var reply = await agent.AskAsync("session/request_permission", JsonNode.Parse(PermissionRequest)).WaitAsync(Timeout);

        Assert.Equal("cancelled", reply["result"]!["outcome"]!["outcome"]!.GetValue<string>());
        Assert.Empty(vibe.Permissions);
    }

    [Theory]
    [InlineData(HAICtor.Core.Relay.PermissionChoice.Allow, "allow_once")]
    [InlineData(HAICtor.Core.Relay.PermissionChoice.AllowSession, "allow_always")]
    [InlineData(HAICtor.Core.Relay.PermissionChoice.AllowAlways, "allow_always_permanent")]
    [InlineData(HAICtor.Core.Relay.PermissionChoice.Deny, "reject_once")]
    public void Chat_choices_map_to_vibe_options(HAICtor.Core.Relay.PermissionChoice choice, string option)
    {
        var options = JsonDocument.Parse(PermissionRequest).RootElement.GetProperty("options").EnumerateArray()
            .Select(o => new AcpPermissionOption(o.GetProperty("optionId").GetString()!, o.GetProperty("name").GetString()!, o.GetProperty("kind").GetString()!))
            .ToList();

        Assert.Equal(option, VibePermissions.OptionFor(choice, options));
    }

    private static JsonNode SessionWithModels(string id, params string[] models) => new JsonObject
    {
        ["sessionId"] = id,
        ["configOptions"] = new JsonArray(
            new JsonObject
            {
                ["id"] = VibeAgent.ModelConfigId,
                ["currentValue"] = models[0],
                ["options"] = new JsonArray(models.Select(model => (JsonNode)new JsonObject
                {
                    ["value"] = model,
                    ["name"] = model,
                }).ToArray()),
            }),
    };

    private static string SessionUpdate(string update) => $$"""{"sessionId":"addced4d","update":{{update}}}""";

    private static JsonElement Update(string update) =>
        JsonDocument.Parse($$"""{"sessionId":"s1","update":{{update}}}""").RootElement.Clone();

    private const string NewSessionResult = """
        {"sessionId":"addced4d","modes":{"currentModeId":"accept-edits"},"configOptions":[
        {"currentValue":"accept-edits","options":[{"value":"ask","name":"Ask"},{"value":"accept-edits","name":"Accept Edits"},{"value":"auto-approve","name":"Auto Approve"}],"id":"mode","name":"Session Mode","category":"mode","type":"select"},
        {"currentValue":"mistral-large-4-0","options":[{"value":"mistral-large-4-0","name":"Mistral Large 4","_meta":{"thinking_levels":["low","medium","high"]}}],"id":"model","name":"Model","category":"model","type":"select"},
        {"currentValue":"high","options":[{"value":"low","name":"Low"},{"value":"medium","name":"Medium"},{"value":"high","name":"High"}],"id":"thinking","name":"Thinking","category":"thought_level","type":"select"}]}
        """;

    private const string PermissionRequest = """
        {"sessionId":"s1","toolCall":{"toolCallId":"effect-9ba7"},"options":[
        {"optionId":"allow_once","name":"Allow once","kind":"allow_once"},
        {"optionId":"allow_always","name":"Allow for remainder of this session (this exact command)","kind":"allow_always"},
        {"optionId":"allow_always_permanent","name":"Always allow (this exact command)","kind":"allow_always"},
        {"optionId":"reject_once","name":"Deny","kind":"reject_once"}]}
        """;

    private const string ShellCall = """{"toolCallId":"effect-ac89","title":"bash: ls -la","kind":"execute","status":"in_progress","rawInput":{"command":"ls -la"},"_meta":{"tool_name":"bash","effect_kind":"shell"},"sessionUpdate":"tool_call"}""";

    private const string ShellDone = """{"toolCallId":"effect-ac89","kind":"execute","status":"completed","content":[{"content":{"text":"bonjour.txt\n","type":"text"},"type":"content"}],"_meta":{"tool_name":"bash"},"sessionUpdate":"tool_call_update"}""";

    private const string WriteCall = """{"toolCallId":"effect-46af","title":"Writing bonjour.txt","kind":"edit","status":"in_progress","content":[{"path":"C:\\travail\\bonjour.txt","newText":"bonjour","type":"diff"}],"rawInput":{"filePath":"C:\\travail\\bonjour.txt","content":"bonjour"},"_meta":{"tool_name":"write_file","effect_kind":"file_write"},"sessionUpdate":"tool_call"}""";

    /// <summary>
    /// Faux agent ACP : lit les messages du client, répond aux méthodes préparées (les autres restent sans réponse),
    /// et peut envoyer ses propres requêtes.
    /// </summary>
    [Fact]
    public async Task Vibe_agent_reopens_the_session_on_a_new_agent_with_the_replayed_thread()
    {
        using var first = new FakeAgent();
        first.Answer("initialize", _ => new JsonObject());
        first.Answer("session/new", _ => JsonNode.Parse(NewSessionResult));
        using var vibe = new VibeAgent(first.Client(), "C:\\Projet", action => { lock (first) action(); });
        await vibe.OpenAsync(null, "2.3.2").WaitAsync(Timeout);
        vibe.Transcript.AddNotice("Mistral Vibe", "pas encore lu");

        using var second = new FakeAgent();
        second.Answer("initialize", _ => new JsonObject());
        second.Answer("session/load", _ =>
        {
            second.Notify("session/update", JsonNode.Parse(SessionUpdate("""{"sessionUpdate":"user_message_chunk","messageId":"m1","content":{"type":"text","text":"Fait dans le terminal"}}""")));
            return JsonNode.Parse(NewSessionResult);
        });
        await vibe.ReopenAsync(second.Client(), "2.3.2").WaitAsync(Timeout);
        lock (first)
            vibe.Transcript.Flush();

        Assert.Equal("addced4d", second.Received("session/load")["sessionId"]!.GetValue<string>());
        var entries = vibe.Transcript.TakeReady();
        Assert.Equal("Fait dans le terminal", Assert.Single(entries).Text);
    }

    private sealed class FakeAgent : IDisposable
    {
        private readonly Channel<string> _toClient = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _fromClient = Channel.CreateUnbounded<string>();
        private readonly Dictionary<string, Func<JsonNode?, JsonNode?>> _answers = [];
        private readonly Dictionary<string, (int Code, string Message)> _failures = [];
        private readonly Dictionary<string, JsonNode> _received = [];
        private readonly Dictionary<long, TaskCompletionSource<JsonNode>> _asked = [];
        private long _nextId = 1000;

        public FakeAgent() => Task.Run(ReadAsync);

        public void Answer(string method, Func<JsonNode?, JsonNode?> answer) => _answers[method] = answer;

        public void Fail(string method, int code, string message) => _failures[method] = (code, message);

        public JsonNode Received(string method)
        {
            lock (_received)
                return _received[method];
        }

        public AcpClient Client()
        {
            var connection = Connection();
            var client = new AcpClient(connection);
            connection.Start();
            return client;
        }

        /// <summary>Liaison seule, lecture pas encore lancée.</summary>
        public RpcConnection Connection() => new(new ChannelReader(_toClient.Reader), new ChannelWriter(_fromClient.Writer));

        /// <summary>Ligne envoyée telle quelle au client.</summary>
        public void Send(string line) => _toClient.Writer.TryWrite(line);

        public Task<JsonNode> AskAsync(string method, JsonNode? parameters)
        {
            var id = Interlocked.Increment(ref _nextId);
            var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_asked)
                _asked[id] = answer;
            _toClient.Writer.TryWrite(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString());
            return answer.Task;
        }

        public void Notify(string method, JsonNode? parameters) =>
            _toClient.Writer.TryWrite(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters }.ToJsonString());

        public void Stop() => _toClient.Writer.TryComplete();

        public void Dispose() => Stop();

        private async Task ReadAsync()
        {
            await foreach (var line in _fromClient.Reader.ReadAllAsync())
            {
                var message = JsonNode.Parse(line)!.AsObject();
                if (message["method"]?.GetValue<string>() is not { } method)
                {
                    var id = message["id"]!.GetValue<long>();
                    lock (_asked)
                    {
                        if (_asked.Remove(id, out var pending))
                            pending.TrySetResult(message);
                    }
                    continue;
                }
                var parameters = message["params"];
                lock (_received)
                    _received[method] = parameters?.DeepClone() ?? new JsonObject();
                if (message["id"] is not { } requestId)
                    continue;
                JsonObject reply;
                if (_failures.TryGetValue(method, out var failure))
                    reply = new JsonObject { ["error"] = new JsonObject { ["code"] = failure.Code, ["message"] = failure.Message } };
                else if (_answers.TryGetValue(method, out var answer))
                    reply = new JsonObject { ["result"] = answer(parameters) ?? new JsonObject() };
                else
                    continue;
                reply["jsonrpc"] = "2.0";
                reply["id"] = requestId.DeepClone();
                _toClient.Writer.TryWrite(reply.ToJsonString());
            }
        }
    }

    private sealed class ChannelReader(ChannelReader<string> lines) : TextReader
    {
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await lines.ReadAsync(cancellationToken);
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        public override Task<string?> ReadLineAsync() => ReadLineAsync(CancellationToken.None).AsTask();
    }

    private sealed class ChannelWriter(ChannelWriter<string> lines) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override Task WriteLineAsync(string? value)
        {
            lines.TryWrite(value ?? "");
            return Task.CompletedTask;
        }

        public override Task FlushAsync() => Task.CompletedTask;
    }
}
