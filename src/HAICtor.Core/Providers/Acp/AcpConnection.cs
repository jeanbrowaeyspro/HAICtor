using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Diagnostics;

namespace HAICtor.Core.Providers.Acp;

/// <summary>Erreur JSON-RPC renvoyée par l'agent (code et message).</summary>
public sealed class AcpException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// Liaison JSON-RPC 2.0 avec un agent ACP (Agent Client Protocol), un message JSON par ligne sur l'entrée et la
/// sortie standard du processus. Requêtes de l'agent (autorisations) transmises à <see cref="RequestHandler"/>,
/// notifications (session/update) à <see cref="Notification"/>, levées sur le thread de lecture.
/// </summary>
public sealed class AcpConnection : IDisposable
{
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private long _nextId;
    private int _closed;

    public AcpConnection(TextReader input, TextWriter output)
    {
        _input = input;
        _output = output;
    }

    /// <summary>Notification de l'agent : méthode et paramètres.</summary>
    public event Action<string, JsonElement>? Notification;

    /// <summary>Fin de la liaison (agent arrêté, flux fermé), avec l'erreur de lecture s'il y en a une.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>
    /// Réponse à une requête de l'agent (méthode, paramètres) ; null ou absent : "méthode inconnue". Une exception
    /// <see cref="AcpException"/> est renvoyée comme erreur JSON-RPC.
    /// </summary>
    public Func<string, JsonElement, Task<JsonNode?>>? RequestHandler { get; set; }

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Lance la lecture des messages de l'agent, en tâche de fond.</summary>
    public Task Start() => Task.Run(ReadLoopAsync);

    /// <summary>Requête à l'agent ; résultat JSON, ou <see cref="AcpException"/> si l'agent répond par une erreur.</summary>
    public async Task<JsonElement> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellation = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        if (IsClosed)
            Fail(answer);
        await using var registration = cancellation.Register(() =>
        {
            if (_pending.TryRemove(id, out var pending))
                pending.TrySetCanceled(cancellation);
        });
        await WriteAsync(Message(id, method, parameters));
        return await answer.Task;
    }

    /// <summary>Notification à l'agent (session/cancel), sans réponse attendue.</summary>
    public Task NotifyAsync(string method, JsonNode? parameters) => WriteAsync(Message(null, method, parameters));

    public void Dispose() => Close(null);

    private static JsonObject Message(long? id, string method, JsonNode? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0" };
        if (id is { } value)
            message["id"] = value;
        message["method"] = method;
        if (parameters is not null)
            message["params"] = parameters;
        return message;
    }

    private async Task WriteAsync(JsonNode message)
    {
        var line = message.ToJsonString();
        await _writing.WaitAsync();
        try
        {
            await _output.WriteLineAsync(line);
            await _output.FlushAsync();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Close(exception);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? error = null;
        try
        {
            while (await _input.ReadLineAsync() is { } line)
            {
                if (line.Length == 0)
                    continue;
                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }
                using (document)
                    Dispatch(document.RootElement.Clone());
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            error = exception;
        }
        Close(error);
    }

    private void Dispatch(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return;
        var hasId = message.TryGetProperty("id", out var id);
        if (message.TryGetProperty("method", out var methodElement) && methodElement.GetString() is { } method)
        {
            var parameters = message.TryGetProperty("params", out var p) ? p : default;
            if (hasId)
                AnswerAsync(id, method, parameters).Forget();
            else
                Notification?.Invoke(method, parameters);
            return;
        }
        if (!hasId || id.ValueKind != JsonValueKind.Number || !_pending.TryRemove(id.GetInt64(), out var pending))
            return;
        if (message.TryGetProperty("error", out var error))
            pending.TrySetException(new AcpException(
                error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number ? code.GetInt32() : 0,
                error.TryGetProperty("message", out var text) ? text.GetString() ?? "" : ""));
        else
            pending.TrySetResult(message.TryGetProperty("result", out var result) ? result : default);
    }

    private async Task AnswerAsync(JsonElement id, string method, JsonElement parameters)
    {
        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()) };
        try
        {
            var result = RequestHandler is { } handler ? await handler(method, parameters) : null;
            if (result is null)
                answer["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
            else
                answer["result"] = result;
        }
        catch (AcpException exception)
        {
            answer["error"] = new JsonObject { ["code"] = exception.Code, ["message"] = exception.Message };
        }
        await WriteAsync(answer);
    }

    private void Close(Exception? error)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var pending))
                Fail(pending);
        }
        Closed?.Invoke(error);
    }

    private static void Fail(TaskCompletionSource<JsonElement> pending) =>
        pending.TrySetException(new IOException("ACP agent closed."));
}
