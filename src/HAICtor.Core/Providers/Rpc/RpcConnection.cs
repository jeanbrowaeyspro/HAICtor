using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Diagnostics;

namespace HAICtor.Core.Providers.Rpc;

/// <summary>Erreur JSON-RPC renvoyée par l'agent (code et message).</summary>
public sealed class RpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Requête de l'agent à HAICtor.</summary>
/// <param name="Id">Identifiant de la requête, en JSON brut.</param>
public sealed record RpcRequest(string Id, string Method, JsonElement Parameters);

/// <summary>
/// Liaison JSON-RPC 2.0 avec un agent (ACP pour Mistral Vibe, app-server pour Codex), un message JSON par ligne sur l'entrée et la
/// sortie standard du processus. Requêtes de l'agent (autorisations) transmises à <see cref="RequestHandler"/>,
/// notifications (session/update) à <see cref="Notification"/>, levées sur le thread de lecture.
/// </summary>
public sealed class RpcConnection : IDisposable
{
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private long _nextId;
    private int _closed;

    public RpcConnection(TextReader input, TextWriter output)
    {
        _input = input;
        _output = output;
    }

    /// <summary>Notification de l'agent : méthode et paramètres.</summary>
    public event Action<string, JsonElement>? Notification;

    /// <summary>Fin de la liaison (agent arrêté, flux fermé), avec l'erreur de lecture s'il y en a une.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>
    /// Réponse à une requête de l'agent ; null ou absent : "méthode inconnue". Une exception
    /// <see cref="RpcException"/> est renvoyée comme erreur JSON-RPC.
    /// </summary>
    public Func<RpcRequest, Task<JsonNode?>>? RequestHandler { get; set; }

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Lance la lecture des messages de l'agent, en tâche de fond.</summary>
    public Task Start() => Task.Run(ReadLoopAsync);

    /// <summary>Requête à l'agent ; résultat JSON, ou <see cref="RpcException"/> si l'agent répond par une erreur.</summary>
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
                    TryDispatch(document.RootElement.Clone());
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            error = exception;
        }
        Close(error);
    }

    /// <summary>Un message dont le traitement échoue est écarté : la lecture des suivants continue.</summary>
    private void TryDispatch(JsonElement message)
    {
        try
        {
            Dispatch(message);
        }
        catch (Exception exception)
        {
            Log.Error("Message JSON-RPC non traité", exception);
        }
    }

    private void Dispatch(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return;
        var hasId = message.TryGetProperty("id", out var id);
        if (message.TryGetProperty("method", out var methodElement) && Text(methodElement) is { } method)
        {
            var parameters = message.TryGetProperty("params", out var p) ? p : default;
            if (hasId)
                AnswerAsync(id, method, parameters).Forget();
            else
                Notification?.Invoke(method, parameters);
            return;
        }
        if (!hasId || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number)
            || !_pending.TryRemove(number, out var pending))
            return;
        if (message.TryGetProperty("error", out var error))
            pending.TrySetException(Error(error));
        else
            pending.TrySetResult(message.TryGetProperty("result", out var result) ? result : default);
    }

    /// <summary>Erreur de l'agent, code 0 et message vide pour ce qui manque ou n'a pas la forme prévue.</summary>
    private static RpcException Error(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object)
            return new RpcException(0, Text(error) ?? "");
        var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var value) ? value : 0;
        return new RpcException(code, error.TryGetProperty("message", out var text) ? Text(text) ?? "" : "");
    }

    private static string? Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private async Task AnswerAsync(JsonElement id, string method, JsonElement parameters)
    {
        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()) };
        try
        {
            var result = RequestHandler is { } handler ? await handler(new RpcRequest(id.GetRawText(), method, parameters)) : null;
            if (result is null)
                answer["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
            else
                answer["result"] = result;
        }
        catch (RpcException exception)
        {
            answer["error"] = new JsonObject { ["code"] = exception.Code, ["message"] = exception.Message };
        }
        catch (Exception exception)
        {
            // Sans réponse, l'agent attendrait sans fin.
            Log.Error($"Requête JSON-RPC {method} en échec", exception);
            answer["error"] = new JsonObject { ["code"] = -32603, ["message"] = "Internal error" };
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
        pending.TrySetException(new IOException("Agent closed."));
}
