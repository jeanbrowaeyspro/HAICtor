using HAICtor.Core.Json;
using HAICtor.Core.Storage;
using System.Text.Json;
using System.Text.Json.Nodes;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.ClaudeApp;

/// <summary>
/// Dossier des sessions de l'onglet Code de l'application Claude :
/// %LOCALAPPDATA%\Claude-Data\claude_&lt;id&gt;\claude-code-sessions\&lt;compte&gt;\&lt;organisation&gt;\local_&lt;identifiant&gt;.json.
/// HAICtor les lit, en ajoute de nouveaux et, dans un fichier existant, ne change que les champs voulus (<see cref="Update"/>).
/// </summary>
public sealed class ClaudeAppFolder
{
    private const string FilePrefix = "local_";
    private const string FilePattern = FilePrefix + "*.json";
    private const string BridgeSessionsField = "bridgeSessionIds";

    private readonly FileReadCache<ClaudeAppSession?> _cache = new(Read);

    public ClaudeAppFolder(string directory) => Directory = directory;

    public string Directory { get; }

    /// <summary>Dossier de données de l'application Claude (%LOCALAPPDATA%\Claude-Data).</summary>
    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");

    /// <summary>
    /// Dossier des sessions du compte en cours : parmi ceux qui existent, celui dont une session a été écrite en
    /// dernier. Null si l'application n'est pas installée ou n'a encore aucune session.
    /// </summary>
    public static ClaudeAppFolder? Find(string? root = null)
    {
        root ??= DefaultRoot;
        try
        {
            if (!System.IO.Directory.Exists(root))
                return null;
            var latest = new DirectoryInfo(root).EnumerateDirectories("claude_*")
                .Select(d => new DirectoryInfo(Path.Combine(d.FullName, "claude-code-sessions")))
                .Where(d => d.Exists)
                .SelectMany(d => d.EnumerateDirectories())
                .SelectMany(d => d.EnumerateDirectories())
                .Select(d => (Folder: d, LastWrite: d.EnumerateFiles(FilePattern).Select(f => f.LastWriteTimeUtc).DefaultIfEmpty().Max()))
                .Where(c => c.LastWrite != default)
                .OrderByDescending(c => c.LastWrite)
                .FirstOrDefault();
            return latest.Folder is null ? null : new ClaudeAppFolder(latest.Folder.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Toutes les sessions lisibles du dossier ; un fichier illisible ou en cours d'écriture est ignoré.</summary>
    public IReadOnlyList<ClaudeAppSession> ReadAll()
    {
        List<ClaudeAppSession> sessions = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(Directory).EnumerateFiles(FilePattern).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return sessions;
        }
        foreach (var file in files)
        {
            seen.Add(file.FullName);
            if (_cache.Get(file) is { } session)
                sessions.Add(session);
        }
        _cache.KeepOnly(seen);
        return sessions;
    }

    /// <summary>Session décrite par le fichier, null s'il est illisible ou incomplet.</summary>
    public static ClaudeAppSession? Read(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "sessionId") is not { } appSessionId
                || !Guid.TryParse(Text(root, "cliSessionId"), out var cliSessionId)
                || Text(root, "cwd") is not { Length: > 0 } cwd)
                return null;
            return new ClaudeAppSession(
                appSessionId,
                cliSessionId,
                cwd,
                Text(root, "title") ?? "",
                Date(root, "createdAt"),
                Date(root, "lastActivityAt"),
                root.TryGetProperty("isArchived", out var archived) && archived.ValueKind == JsonValueKind.True,
                Text(root, "model"),
                Text(root, "effort"),
                LastString(root, BridgeSessionsField));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Inscrit la session dans l'application Claude : nouveau fichier local_&lt;nouvel identifiant&gt;.json écrit à
    /// côté puis renommé, en UTF-8 sans BOM. Rend l'identifiant de l'application, null si l'écriture a échoué.
    /// </summary>
    public string? Register(ClaudeAppRegistration registration)
    {
        var appSessionId = FilePrefix + Guid.NewGuid().ToString("D");
        return Write(appSessionId, Serialize(appSessionId, registration), overwrite: false) ? appSessionId : null;
    }

    /// <summary>
    /// Rattache la session Remote Control (session_...) à la session de l'application, comme le fait l'application
    /// pour ses propres sessions : l'application ne l'affiche plus en double dans le groupe "Remote Control".
    /// </summary>
    public bool LinkBridgeSession(string appSessionId, string bridgeSessionId) =>
        Update(appSessionId, root => root[BridgeSessionsField] = new JsonArray(bridgeSessionId));

    /// <summary>
    /// Modifie des champs d'un fichier de session existant ; tous les autres champs sont gardés tels quels. Le fichier
    /// est réécrit à côté puis renommé. Faux si le fichier est absent, illisible ou n'a pas pu être remplacé.
    /// </summary>
    public bool Update(string appSessionId, Action<JsonObject> change)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(FileOf(appSessionId))) is not JsonObject root)
                return false;
            change(root);
            return Write(appSessionId, JsonSerializer.SerializeToUtf8Bytes(root, JsonFile.CompactOptions), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private string FileOf(string appSessionId) => Path.Combine(Directory, appSessionId + ".json");

    /// <summary>Écrit le fichier de session à côté puis le renomme, en UTF-8 sans BOM ; faux en cas d'échec.</summary>
    private bool Write(string appSessionId, byte[] content, bool overwrite)
    {
        // Nom qui ne ressemble pas à un fichier de session : l'application ne lit pas un fichier à moitié écrit.
        var temporary = Path.Combine(Directory, $".haictor-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, FileOf(appSessionId), overwrite);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
            return false;
        }
    }

    /// <summary>Contenu du fichier : JSON compact, champs communs à toutes les sessions de l'application.</summary>
    internal static byte[] Serialize(string appSessionId, ClaudeAppRegistration registration) => JsonText.WriteBytes(writer =>
    {
        writer.WriteStartObject();
        writer.WriteString("sessionId", appSessionId);
        writer.WriteString("cliSessionId", registration.CliSessionId.ToString("D"));
        writer.WriteString("cwd", registration.Cwd);
        writer.WriteString("originCwd", registration.Cwd);
        writer.WriteNumber("createdAt", Milliseconds(registration.CreatedAt));
        writer.WriteNumber("lastActivityAt", Milliseconds(registration.LastActivityAt));
        if (registration.Model is { Length: > 0 } model)
            writer.WriteString("model", model);
        writer.WriteString("effort", registration.Effort);
        writer.WriteBoolean("isArchived", false);
        writer.WriteString("title", registration.Title);
        writer.WriteString("titleSource", "user");
        writer.WriteString("permissionMode", registration.PermissionMode);
        writer.WriteStartArray("remoteMcpServersConfig");
        writer.WriteEndArray();
        writer.WriteBoolean("lastSpawnRootDetected", false);
        if (registration.BridgeSessionId is { } bridgeSessionId)
        {
            writer.WriteStartArray(BridgeSessionsField);
            writer.WriteStringValue(bridgeSessionId);
            writer.WriteEndArray();
        }
        writer.WriteBoolean("remoteControlAutoEligible", false);
        writer.WriteNull("steeredByRemoteClient");
        writer.WriteStartArray("alwaysAllowedReasons");
        writer.WriteEndArray();
        writer.WriteStartArray("sessionPermissionUpdates");
        writer.WriteEndArray();
        writer.WriteBoolean("reportFindingsCard", true);
        writer.WriteStartObject("spawnSeed");
        writer.WriteEndObject();
        writer.WriteEndObject();
    }, new JsonWriterOptions { Encoder = JsonText.Encoder });

    private static string? LastString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            && value.EnumerateArray().LastOrDefault() is { ValueKind: JsonValueKind.String } last
            ? last.GetString()
            : null;

    private static DateTime Date(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime
            : DateTime.MinValue;

    private static long Milliseconds(DateTime date) => new DateTimeOffset(date).ToUnixTimeMilliseconds();
}
