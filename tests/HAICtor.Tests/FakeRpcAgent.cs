using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Providers.Rpc;

namespace HAICtor.Tests;

/// <summary>Faux agent JSON-RPC en mémoire (vibe-acp, codex app-server) : réponses préparées, notifications et demandes.</summary>
internal sealed class FakeRpcAgent : IDisposable
{
    private readonly Channel<string> _toClient = Channel.CreateUnbounded<string>();
    private readonly Channel<string> _fromClient = Channel.CreateUnbounded<string>();
    private readonly Dictionary<string, Func<JsonNode?, JsonNode?>> _answers = [];
    private readonly Dictionary<string, (int Code, string Message)> _failures = [];
    private readonly Dictionary<string, JsonNode> _received = [];
    private readonly Dictionary<long, TaskCompletionSource<JsonNode>> _asked = [];
    private long _nextId = 1000;

    public FakeRpcAgent() => Task.Run(ReadAsync);

    public void Answer(string method, Func<JsonNode?, JsonNode?> answer) => _answers[method] = answer;

    public void Fail(string method, int code, string message) => _failures[method] = (code, message);

    /// <summary>Attend une demande du client, qui peut être en route.</summary>
    public async Task<JsonNode> ReceivedAsync(string method)
    {
        for (var tries = 0; tries < 500; tries++)
        {
            lock (_received)
            {
                if (_received.Remove(method, out var parameters))
                    return parameters;
            }
            await Task.Delay(10);
        }
        throw new TimeoutException(method);
    }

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

    public CodexClient Codex()
    {
        var connection = Connection();
        var client = new CodexClient(connection);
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

internal sealed class ChannelReader(ChannelReader<string> lines) : TextReader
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

internal sealed class ChannelWriter(ChannelWriter<string> lines) : TextWriter
{
    public override Encoding Encoding => Encoding.UTF8;

    public override Task WriteLineAsync(string? value)
    {
        lines.TryWrite(value ?? "");
        return Task.CompletedTask;
    }

    public override Task FlushAsync() => Task.CompletedTask;
}
