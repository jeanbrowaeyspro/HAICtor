using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Json;
using HAICtor.Core.Providers.Rpc;

namespace HAICtor.Core.Providers.Codex;

/// <summary>Modèle de Codex : niveaux de réflexion du plus faible au plus fort.</summary>
public sealed record CodexModel(string Id, string Name, IReadOnlyList<string> Efforts, bool IsDefault);

/// <summary>Compte ChatGPT connecté.</summary>
/// <param name="Type">Moyen de connexion : <see cref="ChatGpt"/> pour l'abonnement, "apiKey" pour une clé facturée à l'usage.</param>
public sealed record CodexAccount(string Email, string Plan, string Type = CodexAccount.ChatGpt)
{
    public const string ChatGpt = "chatgpt";
}

/// <summary>Session gardée par Codex, telle que sa liste la donne.</summary>
public sealed record CodexThread(string Id, string Name, string Directory, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Fil ouvert : identifiant, modèle et niveau de réflexion en vigueur, historique.</summary>
public sealed record CodexOpened(string Id, string Model, string Effort, JsonElement Thread);

/// <summary>Client de codex app-server : ce que HAICtor lui demande, sans état de session.</summary>
public sealed class CodexClient
{
    /// <summary>Code de l'erreur levée quand aucun compte n'est connecté.</summary>
    public const int AuthRequiredCode = -32000;

    private const int PageSize = 100;

    private readonly RpcConnection _connection;

    public CodexClient(RpcConnection connection)
    {
        _connection = connection;
        _connection.Notification += (method, parameters) => Notification?.Invoke(method, parameters);
        _connection.RequestHandler = request => RequestHandler?.Invoke(request) ?? Task.FromResult<JsonNode?>(null);
        _connection.Closed += _ => Closed?.Invoke();
    }

    /// <summary>Notification de Codex, sur le fil de lecture.</summary>
    public event Action<string, JsonElement>? Notification;

    /// <summary>codex app-server s'est arrêté.</summary>
    public event Action? Closed;

    /// <summary>Demande de Codex (autorisation, question).</summary>
    public Func<RpcRequest, Task<JsonNode?>>? RequestHandler { get; set; }

    /// <summary>Fil d'une notification ou d'une demande.</summary>
    public static string? ThreadOf(JsonElement parameters) => JsonText.Text(parameters, "threadId");

    public async Task InitializeAsync(string clientName, string clientVersion)
    {
        await _connection.RequestAsync("initialize", new JsonObject
        {
            ["clientInfo"] = new JsonObject { ["name"] = clientName, ["version"] = clientVersion },
            ["capabilities"] = new JsonObject { ["experimentalApi"] = true },
        });
        await _connection.NotifyAsync("initialized", null);
    }

    public Task<JsonElement> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellation = default) =>
        _connection.RequestAsync(method, parameters, cancellation);

    /// <summary>Compte connecté, null sinon.</summary>
    public async Task<CodexAccount?> GetAccountAsync()
    {
        var answer = await RequestAsync("account/read", new JsonObject());
        return answer.TryGetProperty("account", out var account) && account.ValueKind == JsonValueKind.Object
            ? new CodexAccount(JsonText.Text(account, "email") ?? "", JsonText.Text(account, "planType") ?? "",
                JsonText.Text(account, "type") ?? "")
            : null;
    }

    /// <summary>Lève une <see cref="RpcException"/> de code <see cref="AuthRequiredCode"/> si aucun compte n'est connecté.</summary>
    public async Task RequireAccountAsync()
    {
        if (await GetAccountAsync() is null)
            throw new RpcException(AuthRequiredCode, "Codex is not connected to a ChatGPT account.");
    }

    /// <summary>
    /// Connexion au compte ChatGPT : <paramref name="openPage"/> ouvre la page de connexion, puis Codex annonce la fin. Une
    /// annulation est transmise à Codex, qui cesse d'attendre.
    /// </summary>
    public async Task LoginAsync(Action<string> openPage, CancellationToken cancellation = default)
    {
        var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNotification(string method, JsonElement parameters)
        {
            if (method == "account/login/completed")
                done.TrySetResult(parameters);
        }
        void OnClosed() => done.TrySetException(new IOException("Codex closed."));
        Notification += OnNotification;
        Closed += OnClosed;
        try
        {
            var started = await RequestAsync("account/login/start", new JsonObject { ["type"] = "chatgpt" }, cancellation);
            if (JsonText.Text(started, "authUrl") is not { } page)
                throw new RpcException(0, "Codex gave no login page.");
            openPage(page);
            JsonElement result;
            try
            {
                result = await done.Task.WaitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                await RequestAsync("account/login/cancel", new JsonObject { ["loginId"] = JsonText.Text(started, "loginId") }, CancellationToken.None);
                throw;
            }
            if (!result.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                throw new RpcException(0, JsonText.Text(result, "error") ?? "Login failed.");
        }
        finally
        {
            Notification -= OnNotification;
            Closed -= OnClosed;
        }
    }

    public Task LogoutAsync() => RequestAsync("account/logout", null);

    /// <summary>Jauges du forfait, null si Codex n'en donne pas.</summary>
    public async Task<CodexPlanUsage?> GetPlanUsageAsync() =>
        CodexPlanUsage.Read(await RequestAsync("account/rateLimits/read", null));

    /// <summary>Modèles proposés à l'utilisateur.</summary>
    public async Task<IReadOnlyList<CodexModel>> GetModelsAsync() =>
        [.. (await ListAsync("model/list", new JsonObject()))
            .Where(model => !IsTrue(model, "hidden") && JsonText.Text(model, "model") is { Length: > 0 })
            .Select(model => new CodexModel(JsonText.Text(model, "model")!, JsonText.Text(model, "displayName") ?? JsonText.Text(model, "model")!,
                [.. CodexItems.Elements(model, "supportedReasoningEfforts").Select(effort => JsonText.Text(effort, "reasoningEffort")).OfType<string>()],
                IsTrue(model, "isDefault")))];

    /// <summary>Skills activés pour un dossier, avec le chemin de leur fichier.</summary>
    public async Task<IReadOnlyList<CodexSkill>> GetSkillsAsync(string directory)
    {
        var answer = await RequestAsync("skills/list", new JsonObject { ["cwds"] = new JsonArray(directory) });
        return [.. CodexItems.Elements(answer, "data").SelectMany(entry => CodexItems.Elements(entry, "skills"))
            .Where(skill => IsTrue(skill, "enabled") && JsonText.Text(skill, "name") is { Length: > 0 } && JsonText.Text(skill, "path") is { Length: > 0 })
            .Select(skill => new CodexSkill(JsonText.Text(skill, "name")!, JsonText.Text(skill, "description") ?? "", JsonText.Text(skill, "path")!))
            .DistinctBy(skill => skill.Name)];
    }

    /// <summary>Sessions de l'utilisateur gardées par Codex (terminal, application, HAICtor), sans celles des sous-agents.</summary>
    public async Task<IReadOnlyList<CodexThread>> GetThreadsAsync(bool archived = false) =>
        [.. (await ListAsync("thread/list", new JsonObject
            {
                ["archived"] = archived,
                ["sourceKinds"] = new JsonArray("cli", "vscode", "appServer"),
            }))
            .Where(thread => !IsTrue(thread, "ephemeral") && JsonText.Text(thread, "id") is not null)
            .Select(thread => new CodexThread(JsonText.Text(thread, "id")!,
                JsonText.Text(thread, "name") is { Length: > 0 } name ? name : FirstLine(JsonText.Text(thread, "preview") ?? ""),
                JsonText.Text(thread, "cwd") ?? "", Time(thread, "createdAt"), Time(thread, "updatedAt")))];

    /// <summary>Nouveau fil dans <paramref name="directory"/>.</summary>
    public async Task<CodexOpened> StartThreadAsync(string directory, CodexSettings settings, bool ephemeral = false)
    {
        var parameters = settings.ForThread(new JsonObject { ["cwd"] = directory });
        if (ephemeral)
            parameters["ephemeral"] = true;
        return Opened(await RequestAsync("thread/start", parameters));
    }

    /// <summary>Fil repris, avec son historique.</summary>
    public async Task<CodexOpened> ResumeThreadAsync(string threadId, string directory, CodexSettings settings) =>
        Opened(await RequestAsync("thread/resume", settings.ForThread(new JsonObject { ["threadId"] = threadId, ["cwd"] = directory })));

    /// <summary>Fil avec son historique, sans le reprendre.</summary>
    public async Task<JsonElement> ReadThreadAsync(string threadId) =>
        (await RequestAsync("thread/read", new JsonObject { ["threadId"] = threadId, ["includeTurns"] = true })).TryGetProperty("thread", out var thread)
            ? thread
            : default;

    /// <summary>Copie durable d'un fil ; identifiant de la copie.</summary>
    /// <param name="lastTurnId">Dernier tour copié, null pour le fil entier.</param>
    public async Task<string> ForkAsync(string threadId, string? lastTurnId = null)
    {
        var copy = Opened(await RequestAsync("thread/fork", new JsonObject
        {
            ["threadId"] = threadId,
            ["lastTurnId"] = lastTurnId,
            ["excludeTurns"] = true,
        })).Id;
        // Reprise par un autre codex app-server : celui-ci n'a plus à la suivre.
        await ForgetAsync(copy);
        return copy;
    }

    public Task RenameAsync(string threadId, string name) =>
        RequestAsync("thread/name/set", new JsonObject { ["threadId"] = threadId, ["name"] = name });

    public Task ArchiveAsync(string threadId, bool archived) =>
        RequestAsync(archived ? "thread/archive" : "thread/unarchive", new JsonObject { ["threadId"] = threadId });

    public Task DeleteAsync(string threadId) => RequestAsync("thread/delete", new JsonObject { ["threadId"] = threadId });

    /// <summary>
    /// Réponse d'un modèle à une demande faite sur une copie jetable du fil, en lecture seule et sans autorisation possible.
    /// La copie n'est pas gardée par Codex.
    /// </summary>
    public async Task<string?> AskOnCopyAsync(string threadId, string model, string request, CancellationToken cancellation = default)
    {
        var copy = Opened(await RequestAsync("thread/fork", new JsonObject
        {
            ["threadId"] = threadId,
            ["ephemeral"] = true,
            ["excludeTurns"] = true,
            ["model"] = model,
            ["approvalPolicy"] = "never",
            ["sandbox"] = "read-only",
        }, cancellation)).Id;
        var reply = new StringBuilder();
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNotification(string method, JsonElement parameters)
        {
            if (ThreadOf(parameters) != copy)
                return;
            if (method == "item/completed" && parameters.TryGetProperty("item", out var item) && JsonText.Text(item, "type") == "agentMessage")
                reply.Append(JsonText.Text(item, "text")).Append('\n');
            else if (method == "turn/completed")
                done.TrySetResult(parameters.TryGetProperty("turn", out var turn) && JsonText.Text(turn, "status") == "completed" ? reply.ToString().Trim() : null);
        }
        void OnClosed() => done.TrySetResult(null);
        Notification += OnNotification;
        Closed += OnClosed;
        try
        {
            var started = await RequestAsync("turn/start", new JsonObject
            {
                ["threadId"] = copy,
                ["input"] = new JsonArray(Text(request)),
                ["model"] = model,
                ["effort"] = "low",
            }, cancellation);
            try
            {
                return await done.Task.WaitAsync(cancellation);
            }
            catch (OperationCanceledException) when (started.TryGetProperty("turn", out var turn))
            {
                await InterruptAsync(copy, JsonText.Text(turn, "id") ?? "");
                throw;
            }
        }
        finally
        {
            Notification -= OnNotification;
            Closed -= OnClosed;
            await ForgetAsync(copy);
        }
    }

    public Task InterruptAsync(string threadId, string turnId) =>
        RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = threadId, ["turnId"] = turnId });

    /// <summary>Ouvre un fil avec des paramètres propres à l'appelant ; rend son identifiant.</summary>
    public async Task<string> StartThreadAsync(JsonObject parameters) => Opened(await RequestAsync("thread/start", parameters)).Id;

    /// <summary>Fil jetable qui ne sert plus.</summary>
    public async Task ForgetAsync(string threadId)
    {
        try
        {
            await RequestAsync("thread/unsubscribe", new JsonObject { ["threadId"] = threadId });
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Info($"Codex : fil jetable non refermé ({exception.Message})");
        }
    }

    /// <summary>Texte d'un message.</summary>
    public static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray() };

    private static CodexOpened Opened(JsonElement answer)
    {
        if (!answer.TryGetProperty("thread", out var thread) || JsonText.Text(thread, "id") is not { } id)
            throw new RpcException(0, "Codex opened no session.");
        return new CodexOpened(id, JsonText.Text(answer, "model") ?? "", JsonText.Text(answer, "reasoningEffort") ?? "", thread);
    }

    /// <summary>Liste donnée par pages, lue en entier.</summary>
    private async Task<List<JsonElement>> ListAsync(string method, JsonObject parameters)
    {
        parameters["limit"] = PageSize;
        List<JsonElement> all = [];
        while (true)
        {
            var page = await RequestAsync(method, (JsonObject)parameters.DeepClone());
            all.AddRange(CodexItems.Elements(page, "data"));
            if (JsonText.Text(page, "nextCursor") is not { Length: > 0 } next)
                return all;
            parameters["cursor"] = next;
        }
    }

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateTimeOffset Time(JsonElement element, string name) =>
        DateTimeOffset.FromUnixTimeSeconds(element.TryGetProperty(name, out var value) && value.TryGetInt64(out var seconds) ? seconds : 0);

    private static string FirstLine(string text) => text.Trim().Split('\n')[0].Trim();
}

/// <summary>Skill de Codex : nom, description et fichier.</summary>
public sealed record CodexSkill(string Name, string Description, string Path);
