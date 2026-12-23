using System.Text.Json;
using System.Text.RegularExpressions;
using HAICtor.Core.Storage;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>Plugin rangé dans un autre dépôt que sa marketplace : adresse, sous-dossier, et état à prendre (null : le dernier).</summary>
public sealed record ExternalPlugin(string Url, string? Path, string? Reference);

/// <summary>Plugin d'une marketplace : dossier dans son dépôt, ou autre dépôt. Ni l'un ni l'autre : source non prise en charge.</summary>
public sealed record MarketplacePlugin(string Name, string Description, string? Folder, ExternalPlugin? External);

/// <summary>Dépôt de plugins au format de Claude Code (.claude-plugin\marketplace.json), lu dans son clone.</summary>
public sealed partial class PluginMarketplace(string directory)
{
    public string Directory => directory;

    private string CatalogFile => Path.Combine(directory, ".claude-plugin", "marketplace.json");

    /// <summary>Le dépôt contient un catalogue de plugins.</summary>
    public bool Exists => File.Exists(CatalogFile);

    public static string ManifestOf(string folder) => Path.Combine(folder, ".claude-plugin", "plugin.json");

    /// <summary>Version de plugin.json, null si elle manque.</summary>
    public static string? VersionOf(string manifest) =>
        VersionPattern().Match(manifest) is { Success: true } match ? match.Groups[1].Value : null;

    public IReadOnlyList<MarketplacePlugin> Plugins()
    {
        if (JsonFile.TryReadRoot(CatalogFile) is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty("plugins", out var plugins) || plugins.ValueKind != JsonValueKind.Array)
            return [];
        var pluginRoot = root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object ? Text(metadata, "pluginRoot") : null;
        return plugins.EnumerateArray()
            .Where(entry => entry.ValueKind == JsonValueKind.Object && Text(entry, "name") is { } name && IsFolderName(name)
                && entry.TryGetProperty("source", out _))
            .Select(entry =>
            {
                var source = entry.GetProperty("source");
                return new MarketplacePlugin(Text(entry, "name")!, Text(entry, "description") ?? "",
                    source.ValueKind == JsonValueKind.String ? Resolve(source.GetString()!, pluginRoot) : null,
                    source.ValueKind == JsonValueKind.Object ? External(source) : null);
            })
            .ToList();
    }

    /// <summary>Le nom d'un plugin devient un nom de dossier et de lien : rien d'autre que des lettres, chiffres, "-", "_" et ".".</summary>
    public static bool IsFolderName(string name) => FolderNamePattern().IsMatch(name);

    /// <summary>Dossier du plugin dans le dépôt, null s'il n'y est pas.</summary>
    public string? FolderOf(string plugin) => Plugins().FirstOrDefault(p => p.Name == plugin)?.Folder;

    private string? Resolve(string source, string? pluginRoot) =>
        Inside(directory, source.StartsWith('.') || pluginRoot is null ? source : Path.Combine(pluginRoot, source));

    /// <summary>Sous-dossier existant de <paramref name="root"/>, null s'il manque ou sort du dossier.</summary>
    public static string? Inside(string root, string relative)
    {
        root = Path.GetFullPath(root).TrimEnd('\\');
        var folder = Path.GetFullPath(Path.Combine(root, relative)).TrimEnd('\\');
        var inside = folder.Equals(root, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        return inside && System.IO.Directory.Exists(folder) ? folder : null;
    }

    private static ExternalPlugin? External(JsonElement source)
    {
        var url = Text(source, "source") switch
        {
            "github" => Text(source, "repo") is { } repository ? $"https://github.com/{repository}.git" : null,
            "url" or "git-subdir" => Text(source, "url"),
            _ => null,
        };
        var reference = Text(source, "sha") ?? Text(source, "ref");
        // Seulement https : ni chemin local, ni protocole de git qui lance un programme, ni option de git déguisée.
        return url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true && reference?.StartsWith('-') != true
            ? new ExternalPlugin(url, Text(source, "path"), reference)
            : null;
    }

    /// <summary>
    /// Version du plugin augmentée du dernier chiffre dans plugin.json, et dans l'entrée du plugin de marketplace.json
    /// si elle y figure. Faux si plugin.json n'a pas de version reconnue.
    /// </summary>
    public bool RaiseVersion(string folder, string plugin)
    {
        var manifest = ManifestOf(folder);
        if (!File.Exists(manifest) || !Raise(manifest, out var from, out var to))
            return false;
        var text = File.ReadAllText(CatalogFile);
        var entry = Regex.Match(text, "\"name\"\\s*:\\s*\"" + Regex.Escape(plugin) + "\"");
        if (entry.Success)
        {
            var next = text.IndexOf("\"name\"", entry.Index + entry.Length, StringComparison.Ordinal);
            var end = next < 0 ? text.Length : next;
            var version = VersionPattern().Match(text[..end], entry.Index);
            if (version.Success && version.Groups[1].Value == from)
                File.WriteAllText(CatalogFile, text[..version.Groups[1].Index] + to + text[(version.Groups[1].Index + version.Groups[1].Length)..]);
        }
        return true;
    }

    /// <summary>Augmente la première version du fichier : rend l'ancienne et la nouvelle.</summary>
    private static bool Raise(string file, out string from, out string to)
    {
        var text = File.ReadAllText(file);
        var match = VersionPattern().Match(text);
        from = to = "";
        if (!match.Success)
            return false;
        from = match.Groups[1].Value;
        var parts = from.Split('.');
        parts[^1] = (int.Parse(parts[^1]) + 1).ToString();
        to = string.Join('.', parts);
        File.WriteAllText(file, text[..match.Groups[1].Index] + to + text[(match.Groups[1].Index + match.Groups[1].Length)..]);
        return true;
    }

    [GeneratedRegex("\"version\"\\s*:\\s*\"(\\d+(?:\\.\\d+)*)\"")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$")]
    private static partial Regex FolderNamePattern();
}
