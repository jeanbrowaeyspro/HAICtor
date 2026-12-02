using HAICtor.Core.Chat.Input;

namespace HAICtor.Core.Extensions;

/// <summary>Skill trouvé sur le disque : nom d'appel ("plugin:nom" pour un plugin), description, origine, fichier SKILL.md.</summary>
public sealed record SkillInfo(string Name, string Description, string Origin, string File, bool IsEnabled = true);

/// <summary>Skills installés : ceux de l'utilisateur (.claude\skills) puis ceux de chaque plugin installé.</summary>
public static class SkillCatalog
{
    /// <summary>Origine des skills de l'utilisateur.</summary>
    public const string UserOrigin = "Personal";

    /// <summary>Skills (skills/*/SKILL.md) d'un dossier : nom de l'en-tête ou du dossier, fichier, en-tête.</summary>
    public static IEnumerable<(string Name, string File, IReadOnlyDictionary<string, string> FrontMatter)> In(string folder)
    {
        var skills = Path.Combine(folder, "skills");
        if (!Directory.Exists(skills))
            yield break;
        IReadOnlyList<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(skills).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var directory in directories)
        {
            var file = Path.Combine(directory, "SKILL.md");
            if (!File.Exists(file))
                continue;
            var frontMatter = FrontMatter.Read(file);
            yield return (frontMatter.GetValueOrDefault("name") ?? Path.GetFileName(directory), file, frontMatter);
        }
    }

    /// <summary>Skills de l'utilisateur puis des plugins installés, triés par nom.</summary>
    /// <param name="configDirectory">Dossier de config de Claude Code.</param>
    public static IReadOnlyList<SkillInfo> Read(string configDirectory, IEnumerable<PluginInfo> plugins)
    {
        var skills = In(configDirectory).Select(skill => Info(skill, prefix: "", UserOrigin, enabled: true)).ToList();
        foreach (var plugin in plugins.Where(plugin => plugin.InstallPath is not null))
            skills.AddRange(In(plugin.InstallPath!).Select(skill => Info(skill, plugin.Name + ":", plugin.Name, plugin.IsEnabled)));
        return skills.OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static SkillInfo Info((string Name, string File, IReadOnlyDictionary<string, string> FrontMatter) skill, string prefix,
        string origin, bool enabled) =>
        new(prefix + skill.Name, skill.FrontMatter.GetValueOrDefault("description") ?? FrontMatter.FirstLine(skill.File), origin,
            skill.File, enabled);
}
