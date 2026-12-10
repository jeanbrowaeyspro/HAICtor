using System.Globalization;
using System.Text.Json;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Transcripts;

/// <summary>Lecture des champs d'une ligne .jsonl de Claude Code, sans erreur si le champ manque ou n'a pas le bon type.</summary>
internal static class TranscriptJson
{
    public static long Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    /// <summary>Contexte occupé par un appel au modèle (usage) : jetons d'entrée, de cache créé et de cache lu.</summary>
    public static long ContextTokens(JsonElement usage) =>
        Number(usage, "input_tokens") + Number(usage, "cache_creation_input_tokens") + Number(usage, "cache_read_input_tokens");

    public static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static DateTimeOffset Timestamp(JsonElement root) =>
        Text(root, "timestamp") is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : DateTimeOffset.UtcNow;

    /// <summary>Blocs du contenu d'un message (texte, appel d'outil, résultat...).</summary>
    public static IEnumerable<JsonElement> Blocks(JsonElement message) =>
        message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray().Where(block => block.ValueKind == JsonValueKind.Object)
            : [];

    /// <summary>Texte d'un résultat d'outil : chaîne, ou blocs de texte.</summary>
    public static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
            return "";
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";
        return content.ValueKind == JsonValueKind.Array
            ? string.Concat(content.EnumerateArray().Select(b => Text(b, "text")))
            : "";
    }
}
