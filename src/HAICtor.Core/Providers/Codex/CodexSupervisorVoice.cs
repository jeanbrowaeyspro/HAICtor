using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Json;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Supervision;

namespace HAICtor.Core.Providers.Codex;

/// <summary>codex app-server lancé pour le superviseur, client initialisé ; <paramref name="Process"/> l'arrête.</summary>
public sealed record CodexServer(CodexClient Client, IDisposable Process);

/// <summary>
/// Voix du superviseur par Codex : fil jetable sans accès au poste, dont les seuls outils sont ceux de HAICtor. Réservée à un
/// compte ChatGPT : avec une clé d'API, chaque minute serait facturée.
/// </summary>
/// <param name="open">Lance codex app-server.</param>
/// <param name="directory">Dossier de travail neutre du fil.</param>
public sealed class CodexSupervisorVoice(Func<Task<CodexServer>> open, Func<IVoicePeer> createPeer, string directory) : ISupervisorVoice
{
    private CodexServer? _server;
    private IVoicePeer? _peer;
    private CodexVoice? _voice;
    private volatile string? _threadId;
    private volatile bool _closed;

    public event Action<bool>? Speaking;

    public event Action<bool, string>? Said;

    public event Action<string?>? Ended;

    public event Action? LimitReached;

    public event Action<CodexPlanUsage>? PlanUsageChanged;

    public Func<SupervisorCall, Task<SupervisorAnswer>>? Execute { get; set; }

    public async Task StartAsync(SupervisorStart start)
    {
        var peer = _peer = createPeer();
        var opening = peer.OpenAsync(playsSound: true);
        // Lu plus bas ; un échec avant ne doit pas rester sans lecteur.
        _ = opening.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        var server = await open();
        _server = server;
        if (_closed)
        {
            server.Process.Dispose();
            throw new IOException("The voice session was closed.");
        }
        var client = server.Client;
        if (await client.GetAccountAsync() is not { Type: CodexAccount.ChatGpt })
            throw new RpcException(CodexClient.AuthRequiredCode, "Codex is not connected to a ChatGPT account.");
        client.RequestHandler = AnswerAsync;
        client.Notification += OnNotification;
        var thread = await client.StartThreadAsync(Thread(start));
        _threadId = thread;
        var voice = _voice = new CodexVoice(client, peer, thread);
        voice.Heard += (role, _) => Speaking?.Invoke(role == "user");
        voice.Said += (role, text) => Said?.Invoke(role == "user", text);
        voice.Ended += error => Ended?.Invoke(error);
        var options = new JsonObject
        {
            ["includeStartupContext"] = false,
            ["prompt"] = start.Instructions,
            ["initialItems"] = new JsonArray(new JsonObject { ["role"] = "developer", ["text"] = start.Context }),
        };
        if (start.VoiceModel.Length > 0)
            options["model"] = start.VoiceModel;
        await voice.StartAsync(await opening, options);
    }

    private JsonObject Thread(SupervisorStart start)
    {
        var parameters = new JsonObject
        {
            ["cwd"] = directory,
            ["ephemeral"] = true,
            // Ni consignes, ni serveurs MCP, ni outils de la configuration de l'utilisateur : seulement les outils ci-dessous.
            ["isolatedDynamicTools"] = true,
            ["environments"] = new JsonArray(),
            ["approvalPolicy"] = "never",
            ["sandbox"] = "read-only",
            ["developerInstructions"] = start.Instructions + "\n\n" + start.Context,
            ["config"] = new JsonObject { ["model_reasoning_effort"] = "low" },
            ["dynamicTools"] = new JsonArray([.. start.Tools.Select(tool => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.Parameters.DeepClone(),
            })]),
        };
        if (start.Model.Length > 0)
            parameters["model"] = start.Model;
        return parameters;
    }

    /// <summary>Seuls les outils du superviseur sont servis : toute autre demande (autorisation, question) est refusée.</summary>
    private async Task<JsonNode?> AnswerAsync(RpcRequest request)
    {
        if (request.Method != "item/tool/call" || CodexClient.ThreadOf(request.Parameters) != _threadId || Execute is not { } execute)
            return null;
        var arguments = request.Parameters.TryGetProperty("arguments", out var given) ? given : default;
        var answer = await execute(new SupervisorCall(JsonText.Text(request.Parameters, "callId") ?? request.Id,
            JsonText.Text(request.Parameters, "tool") ?? "", arguments));
        return new JsonObject
        {
            ["success"] = answer.Success,
            ["contentItems"] = new JsonArray(new JsonObject { ["type"] = "inputText", ["text"] = answer.Text }),
        };
    }

    private void OnNotification(string method, JsonElement parameters)
    {
        if (method == "account/rateLimits/updated")
        {
            if (CodexPlanUsage.Read(parameters) is { } usage)
                PlanUsageChanged?.Invoke(usage);
            return;
        }
        if (CodexClient.ThreadOf(parameters) != _threadId)
            return;
        switch (method)
        {
            case "error" when IsLimit(parameters):
            case "turn/completed" when parameters.TryGetProperty("turn", out var turn) && IsLimit(turn):
                LimitReached?.Invoke();
                break;
            // Sécurité de plus : le fil est isolé, aucun outil de Codex ne doit s'y lancer.
            case "item/started" when parameters.TryGetProperty("item", out var item)
                && JsonText.Text(item, "type") is "commandExecution" or "fileChange" or "mcpToolCall":
                Log.Warning("Superviseur : outil de Codex non prévu, tour interrompu.");
                InterruptAsync(JsonText.Text(parameters, "turnId") ?? "").Forget();
                break;
        }
    }

    private static bool IsLimit(JsonElement holder) =>
        holder.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
        && JsonText.Text(error, "codexErrorInfo") == "usageLimitExceeded";

    private async Task InterruptAsync(string turnId)
    {
        try
        {
            if (_server is { } server && _threadId is { } thread)
                await server.Client.InterruptAsync(thread, turnId);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Superviseur : tour déjà fini ({exception.Message})");
        }
    }

    public async Task SayAsync(string text)
    {
        if (_voice is not { } voice)
            throw new IOException("The voice session was closed.");
        await voice.SayAsync(text);
    }

    public void PlaySound(bool on) => _peer?.PlaySound(on);

    public async Task StopAsync()
    {
        _closed = true;
        // Micro rendu tout de suite, avant l'échange avec Codex.
        _peer?.Dispose();
        if (_voice is { } voice)
            await voice.StopAsync();
        Dispose();
    }

    public void Dispose()
    {
        _closed = true;
        if (_voice is { } voice)
            voice.Dispose();
        else
            _peer?.Dispose();
        if (_server is not { } server)
            return;
        server.Client.Notification -= OnNotification;
        server.Process.Dispose();
    }
}
