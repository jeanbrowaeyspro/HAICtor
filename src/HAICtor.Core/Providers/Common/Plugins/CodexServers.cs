using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HAICtor.Core.Json;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>
/// Serveurs MCP des plugins pour Codex, qui ne les lit pas dans un plugin lié : tables mcp_servers écrites entre deux
/// repères à la fin de config.toml. Un serveur déjà déclaré par l'utilisateur garde sa déclaration.
/// </summary>
public static partial class CodexServers
{
    public const string FileName = "config.toml";

    private const string Start = "# HAICtor: start of the plugin servers";
    private const string End = "# HAICtor: end of the plugin servers";
    private const string RootVariable = "${CLAUDE_PLUGIN_ROOT}";

    /// <summary>Texte de config.toml avec les serveurs des plugins donnés, sans les précédents.</summary>
    public static string Update(string text, IEnumerable<string> pluginFolders)
    {
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var match = OurBlock().Match(text);
        var kept = match.Success ? text.Remove(match.Index, match.Length) : text;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var tables = pluginFolders.SelectMany(Read)
            .Where(server => !IsDeclared(kept, server.Name) && names.Add(server.Name))
            .Select(server => Table(server.Name, server.Settings)).OfType<string>().ToList();
        if (tables.Count == 0)
            return match.Success ? kept.TrimEnd() is { Length: > 0 } rest ? rest + newLine : "" : text;
        var block = Start + "\n" + string.Join("\n", tables) + End + "\n";
        return (kept.TrimEnd() is { Length: > 0 } head ? head + newLine + newLine : "") + block.ReplaceLineEndings(newLine);
    }

    /// <summary>Serveurs du plugin : .mcp.json (avec ou sans clé mcpServers), ou mcpServers de plugin.json.</summary>
    private static IEnumerable<(string Name, JsonObject Settings)> Read(string folder)
    {
        foreach (var file in new[] { Path.Combine(folder, ".mcp.json"), PluginMarketplace.ManifestOf(folder) })
        {
            if (JsonFile.TryReadRoot(file) is not { ValueKind: JsonValueKind.Object } json)
                continue;
            var root = JsonObject.Create(json)!;
            var servers = root["mcpServers"] as JsonObject ?? (file.EndsWith(".mcp.json", StringComparison.Ordinal) ? root : null);
            foreach (var (name, settings) in servers ?? [])
                if (settings is JsonObject server)
                    yield return (name, (JsonObject)Expand(server, folder)!);
        }
    }

    private static JsonNode? Expand(JsonNode? node, string folder) => node switch
    {
        JsonObject item => new JsonObject(item.Select(e => KeyValuePair.Create(e.Key, Expand(e.Value, folder)))),
        JsonArray list => new JsonArray(list.Select(e => Expand(e, folder)).ToArray()),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(text.Replace(RootVariable, folder.Replace('\\', '/'))),
        _ => node?.DeepClone(),
    };

    /// <summary>Table TOML d'un serveur, null s'il demande une variable que Codex ne sait pas remplacer.</summary>
    private static string? Table(string name, JsonObject server)
    {
        var lines = new List<string> { $"[mcp_servers.{Quote(name)}]" };
        if (Text(server["command"]) is { } command)
        {
            var arguments = (server["args"] as JsonArray ?? []).Select(Text).ToList();
            if (arguments.Append(command).Any(text => text is null || text.Contains("${")))
                return null;
            lines.Add("command = " + Quote(command));
            lines.Add($"args = [{string.Join(", ", arguments.Select(argument => Quote(argument!)))}]");
            var inherited = new List<string>();
            var values = new List<string>();
            foreach (var (key, node) in server["env"] as JsonObject ?? [])
            {
                var value = Text(node) ?? "";
                if (value == "${" + key + "}")
                    inherited.Add(Quote(key));
                else if (value.Contains("${"))
                    return null;
                else
                    values.Add($"{Quote(key)} = {Quote(value)}");
            }
            if (inherited.Count > 0)
                lines.Add($"env_vars = [{string.Join(", ", inherited)}]");
            if (values.Count > 0)
                lines.Add($"env = {{ {string.Join(", ", values)} }}");
        }
        else if (Text(server["url"]) is { } url && !url.Contains("${"))
        {
            lines.Add("url = " + Quote(url));
            var headers = new List<string>();
            foreach (var (key, node) in server["headers"] as JsonObject ?? [])
            {
                var value = Text(node) ?? "";
                if (key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && BearerVariable().Match(value) is { Success: true } bearer)
                    lines.Add("bearer_token_env_var = " + Quote(bearer.Groups[1].Value));
                else if (value.Contains("${"))
                    return null;
                else
                    headers.Add($"{Quote(key)} = {Quote(value)}");
            }
            if (headers.Count > 0)
                lines.Add($"http_headers = {{ {string.Join(", ", headers)} }}");
        }
        else
        {
            return null;
        }
        return string.Join("\n", lines) + "\n";
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Texte entre guillemets : les échappements de JSON sont aussi ceux de TOML.</summary>
    private static string Quote(string text) => "\"" + JsonEncodedText.Encode(text, JsonText.Encoder) + "\"";

    private static bool IsDeclared(string toml, string name) =>
        Regex.IsMatch(toml, @"^[ \t]*\[[ \t]*mcp_servers[ \t]*\.[ \t]*[""']?" + Regex.Escape(name) + @"[""']?[ \t]*[\].]", RegexOptions.Multiline);

    [GeneratedRegex(@"^" + Start + @".*?^" + End + @"[ \t]*\r?\n?", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex OurBlock();

    [GeneratedRegex(@"^Bearer \$\{([A-Za-z0-9_]+)\}$")]
    private static partial Regex BearerVariable();
}
