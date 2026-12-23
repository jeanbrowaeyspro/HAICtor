using System.Text.Json.Nodes;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Supervision;

namespace HAICtor.Tests;

/// <summary>Voix du superviseur face à un faux codex app-server : fil isolé, outils servis, compte d'abonnement exigé.</summary>
public sealed class CodexSupervisorVoiceTests : IDisposable
{
    private static readonly SupervisorStart Start = new("consignes", "contexte", SupervisorTools.Definitions, "petit", "");

    private readonly FakeRpcAgent _server = new();
    private readonly CodexTests.FakePeer _peer = new();
    private readonly Stopper _process = new();
    private readonly CodexSupervisorVoice _voice;
    private string _accountType = "chatgpt";

    public CodexSupervisorVoiceTests()
    {
        _server.Answer("account/read", _ => new JsonObject { ["account"] = new JsonObject { ["type"] = _accountType, ["email"] = "a@b.c", ["planType"] = "plus" } });
        _server.Answer("thread/start", _ => new JsonObject { ["thread"] = new JsonObject { ["id"] = "t1" } });
        _server.Answer("thread/realtime/start", _ =>
        {
            _server.Notify("thread/realtime/sdp", new JsonObject { ["threadId"] = "t1", ["sdp"] = "réponse" });
            return null;
        });
        _server.Answer("thread/realtime/appendSpeech", _ => null);
        _server.Answer("thread/realtime/stop", _ => null);
        _server.Answer("turn/interrupt", _ => null);
        _voice = new CodexSupervisorVoice(() => Task.FromResult(new CodexServer(_server.Codex(), _process)), () => _peer, @"C:\neutre");
    }

    [Fact]
    public async Task Thread_has_only_the_supervisor_tools()
    {
        await _voice.StartAsync(Start);
        var thread = await _server.ReceivedAsync("thread/start");
        Assert.True((bool)thread["ephemeral"]!);
        Assert.True((bool)thread["isolatedDynamicTools"]!);
        Assert.Empty(thread["environments"]!.AsArray());
        Assert.Equal("read-only", (string?)thread["sandbox"]);
        Assert.Equal("petit", (string?)thread["model"]);
        Assert.Equal(SupervisorTools.Definitions.Count, thread["dynamicTools"]!.AsArray().Count);
        var realtime = await _server.ReceivedAsync("thread/realtime/start");
        Assert.False((bool)realtime["includeStartupContext"]!);
        Assert.Equal("consignes", (string?)realtime["prompt"]);
        Assert.Null(realtime["model"]);
        await _voice.SayAsync("Export a fini.");
        Assert.Equal("Export a fini.", (string?)(await _server.ReceivedAsync("thread/realtime/appendSpeech"))["text"]);
        await _voice.StopAsync();
        Assert.True(_peer.IsDisposed);
        Assert.True(_process.IsStopped);
    }

    [Fact]
    public async Task Api_key_account_is_refused()
    {
        _accountType = "apiKey";
        await Assert.ThrowsAsync<RpcException>(() => _voice.StartAsync(Start));
        Assert.Throws<KeyNotFoundException>(() => _server.Received("thread/start"));
        _voice.Dispose();
        Assert.True(_peer.IsDisposed);
        Assert.True(_process.IsStopped);
    }

    [Fact]
    public async Task Tools_are_served_and_other_requests_refused()
    {
        SupervisorCall? call = null;
        _voice.Execute = asked =>
        {
            call = asked;
            return Task.FromResult(new SupervisorAnswer(true, "deux sessions"));
        };
        await _voice.StartAsync(Start);
        var answer = await _server.AskAsync("item/tool/call", new JsonObject
        {
            ["threadId"] = "t1", ["turnId"] = "v1", ["callId"] = "c1", ["tool"] = "list_sessions", ["arguments"] = new JsonObject { ["state"] = "waiting" },
        });
        Assert.True((bool)answer["result"]!["success"]!);
        Assert.Equal("deux sessions", (string?)answer["result"]!["contentItems"]![0]!["text"]);
        Assert.Equal(("c1", "list_sessions", "waiting"), (call!.Id, call.Tool, call.Arguments.GetProperty("state").GetString()!));
        var refused = await _server.AskAsync("item/commandExecution/requestApproval", new JsonObject { ["threadId"] = "t1" });
        Assert.NotNull(refused["error"]);
        _server.Notify("item/started", new JsonObject { ["threadId"] = "t1", ["turnId"] = "v1", ["item"] = new JsonObject { ["type"] = "commandExecution" } });
        Assert.Equal("v1", (string?)(await _server.ReceivedAsync("turn/interrupt"))["turnId"]);
    }

    [Fact]
    public async Task Sentences_and_limit_are_reported()
    {
        var said = new TaskCompletionSource<(bool, string)>();
        var limit = new TaskCompletionSource();
        _voice.Said += (byUser, text) => said.TrySetResult((byUser, text));
        _voice.LimitReached += () => limit.TrySetResult();
        await _voice.StartAsync(Start);
        _server.Notify("thread/realtime/transcript/done", new JsonObject { ["threadId"] = "t1", ["role"] = "user", ["text"] = "Où en est-on ?" });
        Assert.Equal((true, "Où en est-on ?"), await said.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        _server.Notify("error", new JsonObject { ["threadId"] = "t1", ["error"] = new JsonObject { ["message"] = "x", ["codexErrorInfo"] = "usageLimitExceeded" } });
        await limit.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        _voice.Dispose();
        _server.Dispose();
    }

    private sealed class Stopper : IDisposable
    {
        public bool IsStopped { get; private set; }

        public void Dispose() => IsStopped = true;
    }
}
