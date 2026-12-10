using HAICtor.Core.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HAICtor.Core.Storage;

/// <summary>
/// Lecture et écriture des fichiers JSON de HAICtor : indentés, en snake_case, accents lisibles,
/// écriture atomique (fichier temporaire puis remplacement).
/// </summary>
public static class JsonFile
{
    /// <summary>JSON compact, accents écrits tels quels, comme les fichiers de Claude Code.</summary>
    public static readonly JsonSerializerOptions CompactOptions = new() { Encoder = JsonText.Encoder };

    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        Encoder = JsonText.Encoder,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>
    /// Lit un fichier. Fichier absent : valeur par défaut. Fichier illisible : il est mis de côté
    /// (suffixe .illisible-AAAAMMJJ_HHMM) pour ne jamais être écrasé, puis valeur par défaut.
    /// </summary>
    public static T Load<T>(string path, Func<T> createDefault)
    {
        if (!File.Exists(path))
            return createDefault();
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, Options) ?? createDefault();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            File.Move(path, $"{path}.illisible-{DateTime.Now:yyyyMMdd_HHmm}", overwrite: true);
            return createDefault();
        }
    }

    /// <summary>
    /// Racine d'un fichier JSON écrit par un autre programme (virgules finales et commentaires tolérés), indépendante
    /// du fichier ; null si le fichier manque, ne se lit pas ou n'est pas du JSON.
    /// </summary>
    public static JsonElement? TryReadRoot(string file)
    {
        try
        {
            if (!File.Exists(file))
                return null;
            using var document = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Texte d'un fichier synchronisé entre postes : JSON indenté en UTF-8, fins de ligne LF.</summary>
    public static byte[] SyncBytes<T>(T value) =>
        System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Options).ReplaceLineEndings("\n") + "\n");

    /// <summary>Texte reçu d'un autre poste ; null s'il est illisible.</summary>
    public static T? TryDeserialize<T>(byte[] json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            JsonSerializer.Serialize(stream, value, Options);
        File.Move(temp, path, overwrite: true);
    }
}
