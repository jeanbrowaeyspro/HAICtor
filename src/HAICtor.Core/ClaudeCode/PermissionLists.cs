using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Json;

namespace HAICtor.Core.ClaudeCode;

/// <summary>
/// Listes de la clé "permissions" d'un fichier de réglages de Claude Code : règles autorisées, demandées, refusées
/// (allow, ask, deny) et dossiers de travail supplémentaires (additionalDirectories).
/// </summary>
public sealed record PermissionLists(IReadOnlyList<string> Allow, IReadOnlyList<string> Ask, IReadOnlyList<string> Deny,
    IReadOnlyList<string> Directories)
{
    /// <summary>Clés JSON des listes, dans l'ordre de l'indexeur.</summary>
    public static IReadOnlyList<string> Keys { get; } = ["allow", "ask", "deny", "additionalDirectories"];

    public static PermissionLists Empty { get; } = new([], [], [], []);

    public IReadOnlyList<string> this[int index] => index switch
    {
        0 => Allow,
        1 => Ask,
        2 => Deny,
        _ => Directories,
    };

    internal static PermissionLists Of(IReadOnlyList<string>[] lists) => new(lists[0], lists[1], lists[2], lists[3]);

    /// <summary>Listes du fichier ; vides si le fichier manque ou ne se lit pas.</summary>
    public static PermissionLists Read(string file)
    {
        if (Storage.JsonFile.TryReadRoot(file) is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("permissions", out var permissions) || permissions.ValueKind != JsonValueKind.Object)
            return Empty;
        return Of(Keys.Select(key => (IReadOnlyList<string>)(permissions.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList()
            : [])).ToArray());
    }

    /// <summary>
    /// Écrit les listes dans le fichier (créé au besoin) sans toucher à ses autres réglages : liste vide retirée, clé
    /// "permissions" retirée si elle ne contient plus rien. Fins de ligne du fichier gardées.
    /// </summary>
    /// <exception cref="InvalidDataException">Le fichier existe mais n'est pas un objet JSON : il n'est pas écrasé.</exception>
    public void Write(string file)
    {
        var text = File.Exists(file) ? File.ReadAllText(file) : null;
        JsonObject root;
        try
        {
            root = string.IsNullOrWhiteSpace(text)
                ? []
                : JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                    as JsonObject ?? throw new InvalidDataException(file);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(file, exception);
        }

        var permissions = root["permissions"] as JsonObject ?? [];
        for (var index = 0; index < Keys.Count; index++)
            if (this[index].Count == 0)
                permissions.Remove(Keys[index]);
            else
                permissions[Keys[index]] = new JsonArray(this[index].Select(rule => (JsonNode?)JsonValue.Create(rule)).ToArray());
        if (permissions.Count == 0)
            root.Remove("permissions");
        else if (permissions.Parent is null)
            root["permissions"] = permissions;

        var newLine = text?.Contains("\r\n") == true ? "\r\n" : "\n";
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JsonText.Encoder, NewLine = newLine });
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, json + newLine);
    }
}
