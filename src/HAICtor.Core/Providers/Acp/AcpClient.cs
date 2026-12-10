using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Json;

namespace HAICtor.Core.Providers.Acp;

/// <summary>Choix d'un réglage de session (mode, modèle, réflexion) : valeur et nom affiché.</summary>
public sealed record AcpChoice(string Value, string Name, IReadOnlyList<string>? ThinkingLevels = null);

/// <summary>Réglage de session annoncé par l'agent (configOptions) : identifiant, catégorie, valeur courante, choix.</summary>
public sealed record AcpOption(string Id, string Category, string Current, IReadOnlyList<AcpChoice> Choices);

/// <summary>Session ouverte ou reprise : identifiant et réglages (mode, modèle, réflexion).</summary>
public sealed record AcpSession(string SessionId, IReadOnlyList<AcpOption> Options)
{
    public AcpOption? Option(string id) => Options.FirstOrDefault(option => option.Id == id);
}

/// <summary>Session enregistrée par l'agent (session/list).</summary>
public sealed record AcpSavedSession(string SessionId, string Cwd, string? Title, DateTimeOffset? UpdatedAt);

/// <summary>Choix d'une demande d'autorisation : identifiant, libellé, nature (allow_once, allow_always, reject_once...).</summary>
public sealed record AcpPermissionOption(string OptionId, string Name, string Kind);

/// <summary>Demande d'autorisation de l'agent pour un appel d'outil.</summary>
public sealed record AcpPermissionRequest(string SessionId, string ToolCallId, IReadOnlyList<AcpPermissionOption> Options);

/// <summary>Contenu d'un message envoyé à l'agent : texte, image ou fichier texte joint.</summary>
public abstract record AcpPromptPart
{
    public abstract JsonObject ToJson();
}

public sealed record AcpTextPart(string Text) : AcpPromptPart
{
    public override JsonObject ToJson() => new() { ["type"] = "text", ["text"] = Text };
}

public sealed record AcpImagePart(string MimeType, byte[] Data) : AcpPromptPart
{
    public override JsonObject ToJson() =>
        new() { ["type"] = "image", ["mimeType"] = MimeType, ["data"] = Convert.ToBase64String(Data) };
}

public sealed record AcpFilePart(string Path, string Text) : AcpPromptPart
{
    public override JsonObject ToJson() => new()
    {
        ["type"] = "resource",
        ["resource"] = new JsonObject { ["uri"] = new Uri(Path).AbsoluteUri, ["mimeType"] = "text/plain", ["text"] = Text },
    };
}

/// <summary>
/// Client ACP (Agent Client Protocol, version 1) au-dessus d'une liaison JSON-RPC : initialisation, sessions,
/// messages, réglages, autorisations. Ne lit ni n'écrit de fichier pour l'agent (capacités fs et terminal refusées) :
/// l'agent agit lui-même sur le poste.
/// </summary>
public sealed class AcpClient : IDisposable
{
    /// <summary>Erreur de l'agent quand le compte n'est pas connecté (Vibe : "Sign in to Mistral to continue.").</summary>
    public const int AuthRequiredCode = -32000;

    private readonly AcpConnection _connection;

    public AcpClient(AcpConnection connection)
    {
        _connection = connection;
        _connection.Notification += OnNotification;
        _connection.RequestHandler = OnRequestAsync;
    }

    /// <summary>Notification session/update : identifiant de session et paramètres complets.</summary>
    public event Action<string, JsonElement>? SessionUpdate;

    /// <summary>
    /// Demande d'autorisation ; la réponse est l'identifiant du choix retenu, ou null pour "annulée" (tour arrêté).
    /// Sans gestionnaire, la demande est annulée.
    /// </summary>
    public Func<AcpPermissionRequest, Task<string?>>? PermissionHandler { get; set; }

    /// <summary>Méthodes de connexion annoncées par l'agent (identifiants), connues après <see cref="InitializeAsync"/>.</summary>
    public IReadOnlyList<string> AuthMethods { get; private set; } = [];

    public AcpConnection Connection => _connection;

    public async Task InitializeAsync(string clientName, string clientVersion, CancellationToken cancellation = default)
    {
        var result = await _connection.RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = 1,
            ["clientCapabilities"] = new JsonObject
            {
                ["fs"] = new JsonObject { ["readTextFile"] = false, ["writeTextFile"] = false },
                ["terminal"] = false,
            },
            ["clientInfo"] = new JsonObject { ["name"] = clientName, ["version"] = clientVersion },
        }, cancellation);
        AuthMethods = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("authMethods", out var methods)
                      && methods.ValueKind == JsonValueKind.Array
            ? methods.EnumerateArray().Select(method => JsonText.Text(method, "id")).OfType<string>().ToArray()
            : [];
    }

    public async Task<AcpSession> NewSessionAsync(string cwd, CancellationToken cancellation = default)
    {
        var result = await _connection.RequestAsync("session/new", SessionParameters(null, cwd), cancellation);
        return new AcpSession(JsonText.Text(result, "sessionId") ?? throw new AcpException(0, "No session id."), ReadOptions(result));
    }

    /// <summary>Reprend une session enregistrée : l'agent rejoue son historique en session/update avant de répondre.</summary>
    public async Task<AcpSession> LoadSessionAsync(string sessionId, string cwd, CancellationToken cancellation = default)
    {
        var result = await _connection.RequestAsync("session/load", SessionParameters(sessionId, cwd), cancellation);
        return new AcpSession(sessionId, ReadOptions(result));
    }

    /// <summary>Envoie un message ; rend la raison de fin du tour (end_turn, cancelled...).</summary>
    public async Task<string?> PromptAsync(string sessionId, IEnumerable<AcpPromptPart> parts, CancellationToken cancellation = default)
    {
        var result = await _connection.RequestAsync("session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(parts.Select(part => (JsonNode)part.ToJson()).ToArray()),
        }, cancellation);
        return JsonText.Text(result, "stopReason");
    }

    /// <summary>Arrête le tour en cours.</summary>
    public Task CancelAsync(string sessionId) =>
        _connection.NotifyAsync("session/cancel", new JsonObject { ["sessionId"] = sessionId });

    /// <summary>Change un réglage de session ; rend les réglages tels que l'agent les applique.</summary>
    public async Task<IReadOnlyList<AcpOption>> SetOptionAsync(string sessionId, string configId, string value, CancellationToken cancellation = default)
    {
        var result = await _connection.RequestAsync("session/set_config_option", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["configId"] = configId,
            ["value"] = value,
        }, cancellation);
        return ReadOptions(result);
    }

    /// <summary>Sessions enregistrées par l'agent, toutes ou celles d'un dossier.</summary>
    public async Task<IReadOnlyList<AcpSavedSession>> ListSessionsAsync(string? cwd = null, CancellationToken cancellation = default)
    {
        var parameters = new JsonObject();
        if (cwd is not null)
            parameters["cwd"] = cwd;
        var result = await _connection.RequestAsync("session/list", parameters, cancellation);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("sessions", out var sessions)
            || sessions.ValueKind != JsonValueKind.Array)
            return [];
        return sessions.EnumerateArray()
            .Where(session => JsonText.Text(session, "sessionId") is not null)
            .Select(session => new AcpSavedSession(JsonText.Text(session, "sessionId")!, JsonText.Text(session, "cwd") ?? "",
                JsonText.Text(session, "title"),
                DateTimeOffset.TryParse(JsonText.Text(session, "updatedAt"), out var at) ? at : null))
            .ToArray();
    }

    /// <summary>Connexion au compte par la méthode <paramref name="methodId"/> (Vibe : navigateur).</summary>
    public Task AuthenticateAsync(string methodId, CancellationToken cancellation = default) =>
        _connection.RequestAsync("authenticate", new JsonObject { ["methodId"] = methodId }, cancellation);

    /// <summary>Compte connecté (Vibe : _auth/status), null si l'agent ne le dit pas.</summary>
    public async Task<bool?> AuthStatusAsync(CancellationToken cancellation = default)
    {
        var result = await _connection.RequestAsync("_auth/status", new JsonObject(), cancellation);
        return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("authenticated", out var authenticated)
               && authenticated.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? authenticated.GetBoolean()
            : null;
    }

    /// <summary>Supprime une session enregistrée par l'agent.</summary>
    public Task DeleteSessionAsync(string sessionId, CancellationToken cancellation = default) =>
        _connection.RequestAsync("session/delete", new JsonObject { ["sessionId"] = sessionId }, cancellation);

    public void Dispose()
    {
        _connection.Notification -= OnNotification;
        _connection.Dispose();
    }

    private static JsonObject SessionParameters(string? sessionId, string cwd)
    {
        var parameters = new JsonObject();
        if (sessionId is not null)
            parameters["sessionId"] = sessionId;
        parameters["cwd"] = cwd;
        parameters["mcpServers"] = new JsonArray();
        return parameters;
    }

    /// <summary>Réglages (configOptions) d'une réponse ; vide s'ils manquent.</summary>
    public static IReadOnlyList<AcpOption> ReadOptions(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("configOptions", out var options)
            || options.ValueKind != JsonValueKind.Array)
            return [];
        return options.EnumerateArray()
            .Where(option => JsonText.Text(option, "id") is not null)
            .Select(option => new AcpOption(JsonText.Text(option, "id")!, JsonText.Text(option, "category") ?? "",
                JsonText.Text(option, "currentValue") ?? "",
                option.TryGetProperty("options", out var choices) && choices.ValueKind == JsonValueKind.Array
                    ? choices.EnumerateArray()
                        .Where(choice => JsonText.Text(choice, "value") is not null)
                        .Select(choice => new AcpChoice(JsonText.Text(choice, "value")!, JsonText.Text(choice, "name") ?? JsonText.Text(choice, "value")!,
                            ThinkingLevels(choice)))
                        .ToArray()
                    : []))
            .ToArray();
    }

    /// <summary>Niveaux de réflexion d'un modèle (Vibe : _meta.thinking_levels), null s'il n'en donne pas.</summary>
    private static IReadOnlyList<string>? ThinkingLevels(JsonElement choice) =>
        choice.TryGetProperty("_meta", out var meta) && meta.ValueKind == JsonValueKind.Object
        && meta.TryGetProperty("thinking_levels", out var levels) && levels.ValueKind == JsonValueKind.Array
            ? levels.EnumerateArray().Where(level => level.ValueKind == JsonValueKind.String).Select(level => level.GetString()!).ToArray()
            : null;

    private void OnNotification(string method, JsonElement parameters)
    {
        if (method == "session/update" && JsonText.Text(parameters, "sessionId") is { } sessionId)
            SessionUpdate?.Invoke(sessionId, parameters);
    }

    private async Task<JsonNode?> OnRequestAsync(string method, JsonElement parameters)
    {
        if (method != "session/request_permission")
            return null;
        var request = new AcpPermissionRequest(
            JsonText.Text(parameters, "sessionId") ?? "",
            parameters.TryGetProperty("toolCall", out var call) ? JsonText.Text(call, "toolCallId") ?? "" : "",
            parameters.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
                ? options.EnumerateArray()
                    .Where(option => JsonText.Text(option, "optionId") is not null)
                    .Select(option => new AcpPermissionOption(JsonText.Text(option, "optionId")!, JsonText.Text(option, "name") ?? "",
                        JsonText.Text(option, "kind") ?? ""))
                    .ToArray()
                : []);
        var chosen = PermissionHandler is { } handler ? await handler(request) : null;
        var outcome = chosen is null
            ? new JsonObject { ["outcome"] = "cancelled" }
            : new JsonObject { ["outcome"] = "selected", ["optionId"] = chosen };
        return new JsonObject { ["outcome"] = outcome };
    }
}
