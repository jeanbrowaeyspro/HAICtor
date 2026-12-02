using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HAICtor.Core.Json;

/// <summary>
/// Lecture tolérante et écriture en texte du JSON, sans dépendance au reste du cœur : le relais (HAICtor.Relay) lie ce
/// fichier tel quel.
/// </summary>
internal static class JsonText
{
    /// <summary>Encodeur qui laisse les accents et les symboles lisibles.</summary>
    public static JavaScriptEncoder Encoder => JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    /// <summary>Document lu dans <paramref name="json"/>, ou null si le texte n'est pas du JSON. À libérer par l'appelant.</summary>
    public static JsonDocument? TryParse(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Valeur texte d'une propriété ; null si l'élément n'est pas un objet ou si la propriété manque ou n'est pas du texte.</summary>
    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Texte JSON écrit par <paramref name="write"/> (compact par défaut, accents échappés par défaut).</summary>
    public static string Write(Action<Utf8JsonWriter> write, JsonWriterOptions options = default) =>
        Encoding.UTF8.GetString(WriteBytes(write, options));

    /// <summary>Octets UTF-8 du JSON écrit par <paramref name="write"/>.</summary>
    public static byte[] WriteBytes(Action<Utf8JsonWriter> write, JsonWriterOptions options = default)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, options))
            write(writer);
        return stream.ToArray();
    }
}
