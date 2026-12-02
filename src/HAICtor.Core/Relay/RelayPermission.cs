using System.Text.Json;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Relay;

/// <summary>Réponse à une demande d'autorisation donnée dans HAICtor.</summary>
public enum PermissionChoice
{
    Allow,

    /// <summary>Autoriser et ne plus demander : règles proposées par Claude Code (permission_suggestions).</summary>
    AllowAlways,

    Deny,

    /// <summary>Autoriser et ne plus demander jusqu'à la fin de la session : mêmes règles, de portée "session".</summary>
    AllowSession,
}

/// <summary>
/// Réponse donnée dans HAICtor : choix, et pour une question ou un plan, les paramètres de l'outil complétés (réponses
/// d'AskUserQuestion), le mode de permission à prendre (plan accepté), ou le message rendu à Claude (refus).
/// </summary>
/// <param name="Interrupt">Refus qui arrête aussi le tour de Claude, comme Échap dans le terminal.</param>
public sealed record PermissionAnswer(PermissionChoice Choice, string? InputJson = null, string? Mode = null, string? Message = null,
    bool Interrupt = false)
{
    public static implicit operator PermissionAnswer(PermissionChoice choice) => new(choice);
}

/// <summary>
/// Demande d'autorisation d'un outil (hook PermissionRequest) qu'HAICtor.Relay fait attendre pour qu'HAICtor y réponde,
/// questions (AskUserQuestion) et plan à valider (ExitPlanMode) compris :
/// le relais écrit permission-&lt;id&gt;.json dans le dossier de la session, HAICtor écrit permission-&lt;id&gt;.answer.json,
/// le relais rend la décision à Claude Code. Si HAICtor efface la demande, le relais rend la main sans décision et
/// Claude Code affiche sa propre question dans le terminal. Fichier partagé par les deux projets (sans réflexion).
/// </summary>
public sealed record RelayPermission(string Id, DateTimeOffset At, int ProcessId, string Tool, string? Agent, string? InputJson, string? SuggestionsJson)
{
    /// <summary>Délai du hook déclaré à Claude Code (secondes) ; le relais rend la main un peu avant.</summary>
    public const int HookTimeoutSeconds = 3600;

    /// <summary>Attente au plus d'une réponse d'HAICtor, avant de laisser Claude Code demander dans le terminal.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(HookTimeoutSeconds - 60);

    public const string FilePrefix = "permission-";
    private const string RequestSuffix = ".json";
    private const string AnswerSuffix = ".answer.json";

    private const string DenyMessage = "The user denied this tool call in HAICtor.";

    /// <summary>Claude Code propose des règles pour ne plus demander.</summary>
    public bool CanAllowAlways => SuggestionsJson is not null;

    public static string RequestFile(string folder, string id) => Path.Combine(folder, FilePrefix + id + RequestSuffix);

    public static string AnswerFile(string folder, string id) => Path.Combine(folder, FilePrefix + id + AnswerSuffix);

    /// <summary>Nom d'un fichier de demande (ni réponse, ni fichier temporaire).</summary>
    public static bool IsRequestFileName(string name) =>
        name.StartsWith(FilePrefix, StringComparison.Ordinal) && name.EndsWith(RequestSuffix, StringComparison.Ordinal)
        && !name.EndsWith(AnswerSuffix, StringComparison.Ordinal);

    /// <summary>Demande tirée de l'entrée d'un hook PermissionRequest ; null pour un autre hook.</summary>
    public static RelayPermission? FromHookInput(string json, string id, DateTimeOffset at, int processId)
    {
        using var document = TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        if (Text(root, "hook_event_name") != "PermissionRequest" || Text(root, "tool_name") is not { } tool)
            return null;
        return new RelayPermission(id, at, processId, tool, Text(root, "agent_id"), Raw(root, "tool_input", JsonValueKind.Object),
            Raw(root, "permission_suggestions", JsonValueKind.Array));
    }

    /// <summary>Demande relue dans son fichier, ou null s'il est illisible.</summary>
    public static RelayPermission? FromJson(string json)
    {
        using var document = TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        if (Text(root, "id") is not { } id || Text(root, "tool") is not { } tool
            || !root.TryGetProperty("at", out var atValue) || !atValue.TryGetDateTimeOffset(out var at)
            || !root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var processId))
            return null;
        return new RelayPermission(id, at, processId, tool, Text(root, "agent"), Raw(root, "input", JsonValueKind.Object),
            Raw(root, "suggestions", JsonValueKind.Array));
    }

    public string ToJson() => Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteString("id", Id);
        writer.WriteString("at", At);
        writer.WriteNumber("pid", ProcessId);
        writer.WriteString("tool", Tool);
        if (Agent is not null)
            writer.WriteString("agent", Agent);
        if (InputJson is not null)
        {
            writer.WritePropertyName("input");
            writer.WriteRawValue(InputJson);
        }
        if (SuggestionsJson is not null)
        {
            writer.WritePropertyName("suggestions");
            writer.WriteRawValue(SuggestionsJson);
        }
        writer.WriteEndObject();
    });

    /// <summary>
    /// Sortie du hook rendue à Claude Code pour la réponse donnée : paramètres complétés (updatedInput), règles
    /// proposées ou mode de permission (updatedPermissions), message du refus.
    /// </summary>
    public string HookOutput(PermissionAnswer answer) => Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteStartObject("hookSpecificOutput");
        writer.WriteString("hookEventName", "PermissionRequest");
        writer.WriteStartObject("decision");
        if (answer.Choice == PermissionChoice.Deny)
        {
            writer.WriteString("behavior", "deny");
            writer.WriteString("message", answer.Message ?? DenyMessage);
            writer.WriteBoolean("interrupt", answer.Interrupt);
        }
        else
        {
            writer.WriteString("behavior", "allow");
            if (answer.InputJson is not null)
            {
                writer.WritePropertyName("updatedInput");
                writer.WriteRawValue(answer.InputJson);
            }
            if (answer.Choice is PermissionChoice.AllowAlways or PermissionChoice.AllowSession && SuggestionsJson is not null)
            {
                writer.WritePropertyName("updatedPermissions");
                writer.WriteRawValue(answer.Choice == PermissionChoice.AllowSession ? ForSession(SuggestionsJson) : SuggestionsJson);
            }
            else if (answer.Mode is not null)
            {
                writer.WriteStartArray("updatedPermissions");
                writer.WriteStartObject();
                writer.WriteString("type", "setMode");
                writer.WriteString("mode", answer.Mode);
                writer.WriteString("destination", "session");
                writer.WriteEndObject();
                writer.WriteEndArray();
            }
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
    });

    /// <summary>Règles proposées, chacune enregistrée pour la session seulement (rien n'est écrit dans un settings.json).</summary>
    private static string ForSession(string suggestionsJson)
    {
        var suggestions = System.Text.Json.Nodes.JsonNode.Parse(suggestionsJson)!.AsArray();
        foreach (var suggestion in suggestions.OfType<System.Text.Json.Nodes.JsonObject>())
            suggestion["destination"] = "session";
        return suggestions.ToJsonString();
    }

    /// <summary>Contenu d'un fichier de réponse.</summary>
    public static string AnswerJson(PermissionAnswer answer) => Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteString("choice", answer.Choice switch
        {
            PermissionChoice.Allow => "allow",
            PermissionChoice.AllowAlways => "allow_always",
            PermissionChoice.AllowSession => "allow_session",
            _ => "deny",
        });
        if (answer.InputJson is not null)
        {
            writer.WritePropertyName("input");
            writer.WriteRawValue(answer.InputJson);
        }
        if (answer.Mode is not null)
            writer.WriteString("mode", answer.Mode);
        if (answer.Message is not null)
            writer.WriteString("message", answer.Message);
        if (answer.Interrupt)
            writer.WriteBoolean("interrupt", true);
        writer.WriteEndObject();
    });

    /// <summary>Réponse relue dans son fichier, ou null s'il est illisible.</summary>
    public static PermissionAnswer? ReadAnswer(string json)
    {
        using var document = TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        PermissionChoice? choice = Text(root, "choice") switch
        {
            "allow" => PermissionChoice.Allow,
            "allow_always" => PermissionChoice.AllowAlways,
            "allow_session" => PermissionChoice.AllowSession,
            "deny" => PermissionChoice.Deny,
            _ => null,
        };
        return choice is { } known
            ? new PermissionAnswer(known, Raw(root, "input", JsonValueKind.Object), Text(root, "mode"), Text(root, "message"),
                root.TryGetProperty("interrupt", out var interrupt) && interrupt.ValueKind == JsonValueKind.True)
            : null;
    }

    /// <summary>JSON brut d'une propriété du type attendu ; null si elle manque ou si le tableau est vide.</summary>
    private static string? Raw(JsonElement element, string name, JsonValueKind kind) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == kind
        && (kind != JsonValueKind.Array || value.GetArrayLength() > 0)
            ? value.GetRawText()
            : null;
}
