using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;
using System.Text.Json;

namespace HAICtor.Core.Chat.Input;

/// <summary>
/// Contenu du menu "/" d'une session : commandes intégrées de Claude Code, commandes personnalisées
/// (.claude/commands de l'utilisateur et du projet), skills (de l'utilisateur, du projet, des plugins activés) et
/// commandes des plugins, chacune avec sa description, triées par nom. Les fichiers sont lus hors du fil de
/// l'interface et gardés un moment par dossier de config et de projet.
/// </summary>
public sealed class SlashCommandCatalog(TimeSpan? lifetime = null)
{
    private readonly TimedCache<IReadOnlyList<CompletionItem>> _cache = new(lifetime ?? TimeSpan.FromSeconds(30));

    /// <summary>Catalogue partagé par toutes les sessions.</summary>
    public static SlashCommandCatalog Shared { get; } = new();

    /// <param name="configDirectory">Dossier de config de Claude Code (%USERPROFILE%\.claude par défaut).</param>
    /// <param name="projectDirectory">Dossier de travail de la session, null s'il n'est pas connu.</param>
    public async Task<IReadOnlyList<CompletionItem>> GetAsync(string configDirectory, string? projectDirectory)
    {
        var custom = await _cache.GetAsync(configDirectory + "|" + projectDirectory,
            () => Task.FromResult(Read(configDirectory, projectDirectory)));
        // Descriptions des commandes intégrées traduites à chaque demande : la langue peut changer.
        var builtIn = BuiltInCommands.All.Select(command =>
            new CompletionItem("/" + command.Name, Localizer.Instance[command.Description], CompletionKind.Command));
        return builtIn
            .Concat(custom)
            .DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Commandes et skills lus sur le disque : ceux du projet d'abord, puis de l'utilisateur, puis des plugins.</summary>
    public static IReadOnlyList<CompletionItem> Read(string configDirectory, string? projectDirectory)
    {
        var items = new List<CompletionItem>();
        if (projectDirectory is not null)
            items.AddRange(ReadFolder(Path.Combine(projectDirectory, ".claude"), prefix: ""));
        items.AddRange(ReadFolder(configDirectory, prefix: ""));
        foreach (var (name, _, folder) in EnabledPlugins(configDirectory, projectDirectory))
            items.AddRange(ReadFolder(folder, prefix: name + ":"));
        return items;
    }

    /// <summary>Commandes (commands/*.md, sous-dossiers compris) et skills (skills/*/SKILL.md) d'un dossier.</summary>
    private static IEnumerable<CompletionItem> ReadFolder(string folder, string prefix)
    {
        var commands = Path.Combine(folder, "commands");
        if (Directory.Exists(commands))
            foreach (var file in SafeEnumerate(() => Directory.EnumerateFiles(commands, "*.md", SearchOption.AllDirectories)))
                if (Describe(file) is { } description)
                    yield return new CompletionItem("/" + prefix + Path.GetFileNameWithoutExtension(file), description, CompletionKind.Command);

        foreach (var (name, file, frontMatter) in SkillCatalog.In(folder))
            if (Describe(file, frontMatter) is { } description)
                yield return new CompletionItem("/" + prefix + name, description, CompletionKind.Skill);
    }

    /// <summary>Description d'une commande ou d'un skill, null s'il ne s'appelle pas par "/" (user-invocable: false).</summary>
    internal static string? Describe(string file, IReadOnlyDictionary<string, string>? frontMatter = null)
    {
        frontMatter ??= FrontMatter.Read(file);
        if (frontMatter.GetValueOrDefault("user-invocable") is { } invocable && invocable.Equals("false", StringComparison.OrdinalIgnoreCase))
            return null;
        return frontMatter.GetValueOrDefault("description") ?? FrontMatter.FirstLine(file);
    }

    /// <summary>Marketplace que Claude Code donne à un plugin placé directement dans son dossier skills.</summary>
    public const string LinkedMarketplace = "skills-dir";

    /// <summary>
    /// Plugins installés (plugins/installed_plugins.json, ou dossier de skills qui contient un plugin) et activés (enabledPlugins des réglages de l'utilisateur,
    /// puis du projet) : nom, marketplace et dossier d'installation.
    /// </summary>
    internal static IEnumerable<(string Name, string Marketplace, string Folder)> EnabledPlugins(string configDirectory, string? projectDirectory)
    {
        var enabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ClaudeSettings.Files(configDirectory, projectDirectory))
            if (JsonFile.TryReadRoot(file) is { } root && root.TryGetProperty("enabledPlugins", out var plugins) && plugins.ValueKind == JsonValueKind.Object)
                foreach (var plugin in plugins.EnumerateObject())
                    enabled[plugin.Name] = plugin.Value.ValueKind == JsonValueKind.True;

        var linked = Path.Combine(configDirectory, "skills");
        if (Directory.Exists(linked))
            foreach (var folder in SafeEnumerate(() => Directory.EnumerateDirectories(linked).Order(StringComparer.OrdinalIgnoreCase)))
                if (File.Exists(Path.Combine(folder, ".claude-plugin", "plugin.json"))
                    && enabled.GetValueOrDefault(Path.GetFileName(folder) + "@" + LinkedMarketplace, true))
                    yield return (Path.GetFileName(folder), LinkedMarketplace, folder);

        if (JsonFile.TryReadRoot(Path.Combine(configDirectory, "plugins", "installed_plugins.json")) is not { } installed
            || !installed.TryGetProperty("plugins", out var list) || list.ValueKind != JsonValueKind.Object)
            yield break;
        foreach (var plugin in list.EnumerateObject())
        {
            if (!enabled.GetValueOrDefault(plugin.Name) || plugin.Value.ValueKind != JsonValueKind.Array)
                continue;
            var install = plugin.Value.EnumerateArray().LastOrDefault();
            if (install.ValueKind == JsonValueKind.Object && install.TryGetProperty("installPath", out var path)
                && path.GetString() is { Length: > 0 } folder)
            {
                var at = plugin.Name.IndexOf('@');
                yield return at < 0 ? (plugin.Name, "", folder) : (plugin.Name[..at], plugin.Name[(at + 1)..], folder);
            }
        }
    }

    internal static IEnumerable<string> SafeEnumerate(Func<IEnumerable<string>> enumerate)
    {
        try
        {
            return enumerate().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
