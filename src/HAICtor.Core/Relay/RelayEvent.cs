using System.Text.Json;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Relay;

/// <summary>
/// Un hook de Claude Code tel que HAICtor.Relay l'enregistre : heure de réception et champs utiles de l'entrée JSON,
/// une ligne compacte par hook dans <see cref="RelayFiles.EventsFileName"/>. Fichier partagé par les deux projets.
/// </summary>
/// <param name="Session">Identifiant de la session de Claude Code, gardé pour SessionStart seulement (nouveau après un /clear).</param>
public sealed record RelayEvent(DateTimeOffset At, string Event, string? Type = null, string? Source = null, string? Tool = null, string? Agent = null,
    string? Session = null)
{
    private const string AtField = "at";
    private const string EventField = "event";
    private const string TypeField = "type";
    private const string SourceField = "source";
    private const string ToolField = "tool";
    private const string AgentField = "agent";
    private const string SessionField = "session";
    private const string SessionStartEvent = "SessionStart";
    private const string UserPromptSubmitEvent = "UserPromptSubmit";

    /// <summary>
    /// Source d'un UserPromptSubmit qui n'est pas un message de l'utilisateur : fin d'un sous-agent en arrière-plan
    /// ou message d'un sous-agent, remis par Claude Code à la session principale comme un message.
    /// </summary>
    public const string NotificationSource = "notification";

    private static readonly string[] NotificationPrefixes = ["[SYSTEM NOTIFICATION", "<task-notification>", "<agent-message"];

    /// <summary>Événement construit à partir de l'entrée JSON d'un hook, ou null si elle n'en est pas une.</summary>
    public static RelayEvent? FromHookInput(string json, DateTimeOffset at)
    {
        using var document = TryParse(json);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        var name = Text(root, "hook_event_name");
        if (name is null)
            return null;
        var source = name == UserPromptSubmitEvent && IsNotificationPrompt(Text(root, "prompt")) ? NotificationSource : Text(root, "source");
        return new RelayEvent(at, name, Text(root, "notification_type"), source, Text(root, "tool_name"), Text(root, "agent_id"),
            name == SessionStartEvent ? Text(root, "session_id") : null);
    }

    /// <summary>UserPromptSubmit remis par Claude Code et non tapé par l'utilisateur.</summary>
    public bool IsNotification => Event == UserPromptSubmitEvent && Source == NotificationSource;

    private static bool IsNotificationPrompt(string? prompt)
    {
        var text = prompt?.TrimStart();
        return text is not null && NotificationPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>Événement relu dans une ligne de <see cref="RelayFiles.EventsFileName"/>, ou null si la ligne est illisible.</summary>
    public static RelayEvent? FromLine(string line)
    {
        using var document = TryParse(line);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;
        var root = document.RootElement;
        var name = Text(root, EventField);
        if (name is null || !root.TryGetProperty(AtField, out var at) || !at.TryGetDateTimeOffset(out var time))
            return null;
        return new RelayEvent(time, name, Text(root, TypeField), Text(root, SourceField), Text(root, ToolField), Text(root, AgentField),
            Text(root, SessionField));
    }

    /// <summary>Ligne JSON compacte, sans retour à la ligne final.</summary>
    public string ToLine() => Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteString(AtField, At);
        writer.WriteString(EventField, Event);
        WriteOptional(writer, TypeField, Type);
        WriteOptional(writer, SourceField, Source);
        WriteOptional(writer, ToolField, Tool);
        WriteOptional(writer, AgentField, Agent);
        WriteOptional(writer, SessionField, Session);
        writer.WriteEndObject();
    });

    private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
            writer.WriteString(name, value);
    }

}
