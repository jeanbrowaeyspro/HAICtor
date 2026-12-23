using System.Text;
using System.Text.Json.Nodes;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>Plugin de la source, prêt à être lié : nom, dépôt d'où il vient, dossier où il est lu.</summary>
public sealed record SourcePlugin(string Name, string Source, string Folder, string Description);

/// <summary>Lien posé dans le dossier d'un agent ; <paramref name="Previous"/>, cible du lien qu'il a remplacé.</summary>
public sealed record PlacedLink(string Path, string? Previous);

/// <summary>Ce que HAICtor a changé chez les agents de ce poste, à défaire à la désactivation.</summary>
public sealed class DistributionState
{
    public bool Plugins { get; set; }

    public bool Memory { get; set; }

    public List<PlacedLink> Links { get; set; } = [];

    /// <summary>Plugins de Claude Code ("nom@marketplace") remplacés par ceux de la source, avec leur activation d'avant.</summary>
    public Dictionary<string, bool> Replaced { get; set; } = [];

    /// <summary>Dossier de mémoire réglé par l'utilisateur avant la mémoire commune, null s'il n'y en avait pas.</summary>
    public string? MemoryDirectory { get; set; }

    /// <summary>Projets (clés de <see cref="PluginChoices.Projects"/>) dont les réglages de Claude Code portent un choix.</summary>
    public List<string> Projects { get; set; } = [];
}

/// <summary>
/// Distribution des plugins et de la mémoire de la source aux agents du poste : liens vers les plugins, réglages de
/// Claude Code, serveurs MCP de Codex, et contexte donné par le hook à Codex et à Vibe (projets, commandes, mémoire).
/// Chaque application repart des choix et n'écrit que ce qui change.
/// </summary>
public sealed class PluginDistribution
{
    private const string EnabledPlugins = "enabledPlugins";
    private const string MemorySetting = "autoMemoryDirectory";

    private readonly CommonSource _source;
    private readonly IReadOnlyList<AgentLink> _agents;
    private readonly string _stateFile;
    private readonly DistributionState _state;

    public PluginDistribution(CommonSource source, IReadOnlyList<AgentLink> agents, string stateFile)
    {
        _source = source;
        _agents = agents;
        _stateFile = stateFile;
        _state = JsonFile.Load(stateFile, () => new DistributionState());
    }

    public bool HasPlugins => _state.Plugins;

    public bool HasMemory => _state.Memory;

    private IEnumerable<AgentLink> Present => _agents.Where(agent => agent.IsPresent);

    private static string SettingsOf(AgentLink agent) => agent.PathOf("settings.json");

    private static string IdOf(string plugin) => plugin + "@" + SlashCommandCatalog.LinkedMarketplace;

    /// <summary>Pose ou met à jour tout ce que les agents lisent. Rend les plugins qui n'ont pas pu être liés (déjà traduits).</summary>
    public IReadOnlyList<string> Apply(IReadOnlyList<SourcePlugin> plugins, PluginChoices choices)
    {
        _state.Plugins = true;
        var problems = new List<string>();
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var linked = new List<SourcePlugin>();
        foreach (var agent in Present)
            foreach (var plugin in plugins.Where(plugin => agent.TogglesPlugins || choices.IsActiveByDefault(plugin.Name)))
            {
                var path = Path.Combine(agent.PathOf(agent.PluginDirectory), plugin.Name);
                if (Place(path, plugin.Folder))
                {
                    wanted.Add(path);
                    if (agent.TogglesPlugins)
                        linked.Add(plugin);
                }
                else
                {
                    problems.Add(Localizer.Instance.Format("{0} is not linked: {1} already exists.", plugin.Name, path));
                }
            }
        foreach (var link in _state.Links.Where(link => !wanted.Contains(link.Path)).ToList())
            Withdraw(link);

        foreach (var agent in Present.Where(agent => agent.TogglesPlugins))
            JsonSettings.Edit(SettingsOf(agent), root => Toggle(root, linked, choices));
        WriteProjects(linked, choices);
        WriteServers(plugins.Where(plugin => choices.IsActiveByDefault(plugin.Name)).Select(plugin => plugin.Folder));
        WriteContext(plugins, choices);
        Save();
        return problems;
    }

    /// <summary>Lien vers la source. Un lien existant est remplacé, un vrai dossier de l'utilisateur jamais.</summary>
    private bool Place(string path, string target)
    {
        var current = FolderLink.TargetOf(path);
        var known = _state.Links.Exists(link => link.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (current is null && Path.Exists(path))
            return false;
        if (!known)
        {
            _state.Links.Add(new PlacedLink(path, current));
            // Noté avant d'être posé : une interruption laisse un lien que la désactivation saura retirer.
            Save();
        }
        if (current is not null && Path.TrimEndingDirectorySeparator(current).Equals(target, StringComparison.OrdinalIgnoreCase))
            return true;
        FolderLink.Remove(path);
        FolderLink.Create(path, target);
        return true;
    }

    private void Withdraw(PlacedLink link)
    {
        FolderLink.Remove(link.Path);
        if (link.Previous is not null && !Path.Exists(link.Path))
            FolderLink.Create(link.Path, link.Previous);
        _state.Links.Remove(link);
    }

    /// <summary>Réglages généraux de Claude Code : plugins de la source activés ou non, ceux qu'ils remplacent retirés.</summary>
    private void Toggle(JsonObject root, IReadOnlyList<SourcePlugin> plugins, PluginChoices choices)
    {
        var enabled = JsonSettings.Section(root, EnabledPlugins);
        foreach (var id in enabled.Select(e => e.Key).Where(IsLinked).Except(plugins.Select(plugin => IdOf(plugin.Name))).ToList())
            enabled.Remove(id);
        foreach (var plugin in plugins)
        {
            var replaced = plugin.Name + "@" + plugin.Source;
            if (enabled.TryGetPropertyValue(replaced, out var before))
            {
                _state.Replaced.TryAdd(replaced, IsTrue(before));
                enabled.Remove(replaced);
            }
            enabled[IdOf(plugin.Name)] = choices.IsActiveByDefault(plugin.Name);
        }
        // Noté avant d'écrire : les activations d'avant ne sont nulle part ailleurs.
        Save();
    }

    private static bool IsLinked(string id) => id.EndsWith("@" + SlashCommandCatalog.LinkedMarketplace, StringComparison.OrdinalIgnoreCase);

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled;

    /// <summary>Réglages locaux de Claude Code de chaque projet : seulement les écarts avec la liste par défaut.</summary>
    private void WriteProjects(IReadOnlyList<SourcePlugin> plugins, PluginChoices choices)
    {
        foreach (var project in _state.Projects.Union(choices.Projects.Keys).ToList())
        {
            var folder = _source.FromPortable(project);
            if (!Directory.Exists(folder))
                continue;
            var differences = choices.Projects.ContainsKey(project)
                ? plugins.Where(plugin => choices.IsActive(plugin.Name, project) != choices.IsActiveByDefault(plugin.Name)).ToList()
                : [];
            if (differences.Count > 0 && !_state.Projects.Contains(project))
                _state.Projects.Add(project);
            EditProject(folder, enabled =>
            {
                foreach (var plugin in differences)
                    enabled[IdOf(plugin.Name)] = choices.IsActive(plugin.Name, project);
            });
            if (differences.Count == 0)
                _state.Projects.Remove(project);
        }
    }

    private static void EditProject(string folder, Action<JsonObject> add) =>
        JsonSettings.Edit(Path.Combine(folder, ".claude", "settings.local.json"), root =>
        {
            var enabled = JsonSettings.Section(root, EnabledPlugins);
            foreach (var id in enabled.Select(e => e.Key).Where(IsLinked).ToList())
                enabled.Remove(id);
            add(enabled);
            if (enabled.Count == 0)
                root.Remove(EnabledPlugins);
        });

    private void WriteServers(IEnumerable<string> pluginFolders)
    {
        if (Present.OfType<CodexLink>().FirstOrDefault() is not { } codex)
            return;
        var file = codex.PathOf(CodexServers.FileName);
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        var updated = CodexServers.Update(text, pluginFolders);
        if (updated != text)
            File.WriteAllText(file, updated, new UTF8Encoding(false));
    }

    /// <summary>
    /// Ce que le hook ajoute pour Codex et Vibe, qui n'ont pas de choix par projet : écarts de chaque projet, commandes
    /// pour Codex, mémoire. Fichier propre au poste, écrit par HAICtor.
    /// </summary>
    private void WriteContext(IReadOnlyList<SourcePlugin> plugins, PluginChoices choices)
    {
        var commands = plugins.Where(plugin => choices.IsActiveByDefault(plugin.Name)).SelectMany(CommandsOf).ToList();
        var context = new
        {
            Memory = _state.Memory,
            Codex = commands.Count == 0 ? null
                : "Commands of the plugins. When the user types one of them, read its file and follow it, with the rest of the message as its arguments.\n"
                    + string.Join("\n", commands),
            Projects = choices.Projects.Keys.Select(project => new { Folder = _source.FromPortable(project), Text = ProjectText(plugins, choices, project) })
                .Where(project => project.Text.Length > 0).ToList(),
        };
        WriteContextFile(JsonFile.SyncBytes(context));
    }

    private void WriteContextFile(byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_source.ContextFile)!);
        if (!File.Exists(_source.ContextFile) || !File.ReadAllBytes(_source.ContextFile).AsSpan().SequenceEqual(content))
            File.WriteAllBytes(_source.ContextFile, content);
    }

    private static IEnumerable<string> CommandsOf(SourcePlugin plugin)
    {
        var folder = Path.Combine(plugin.Folder, "commands");
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)
                .Select(file => $"- /{plugin.Name}:{Path.GetFileNameWithoutExtension(file)} ({file}): {FrontMatter.Read(file).GetValueOrDefault("description")}")
            : [];
    }

    private static string ProjectText(IReadOnlyList<SourcePlugin> plugins, PluginChoices choices, string project)
    {
        var parts = new List<string>();
        var removed = plugins.Where(plugin => choices.IsActiveByDefault(plugin.Name) && !choices.IsActive(plugin.Name, project)).ToList();
        if (removed.Count > 0)
            parts.Add("Plugins not used in this project, do not use their skills: " + string.Join(", ", removed.Select(plugin => plugin.Name)));
        var added = plugins.Where(plugin => !choices.IsActiveByDefault(plugin.Name) && choices.IsActive(plugin.Name, project)).ToList();
        var skills = added.SelectMany(plugin => SkillCatalog.In(plugin.Folder)
            .Select(skill => $"- {plugin.Name}:{skill.Name} ({skill.File}): {skill.FrontMatter.GetValueOrDefault("description")}")).ToList();
        if (skills.Count > 0)
            parts.Add("Additional skills of this project. When one matches your task, read its file first.\n" + string.Join("\n", skills));
        var commands = added.SelectMany(CommandsOf).ToList();
        if (commands.Count > 0)
            parts.Add("Additional commands of this project. When the user types one of them, read its file and follow it.\n" + string.Join("\n", commands));
        return string.Join("\n\n", parts);
    }

    /// <summary>Retire les plugins de la source et rétablit les liens et les activations d'avant. Les clones restent.</summary>
    public void WithdrawPlugins()
    {
        foreach (var link in _state.Links.ToList())
            Withdraw(link);
        foreach (var agent in Present.Where(agent => agent.TogglesPlugins))
            JsonSettings.Edit(SettingsOf(agent), root =>
            {
                if (root[EnabledPlugins] is not JsonObject enabled)
                    return;
                foreach (var id in enabled.Select(e => e.Key).Where(IsLinked).ToList())
                    enabled.Remove(id);
                foreach (var (id, value) in _state.Replaced)
                    enabled.TryAdd(id, value);
            });
        foreach (var folder in _state.Projects.Select(_source.FromPortable).Where(Directory.Exists))
            EditProject(folder, _ => { });
        WriteServers([]);
        _state.Plugins = false;
        _state.Replaced = [];
        _state.Projects = [];
        WriteContext([], new PluginChoices());
        Save();
    }

    /// <summary>
    /// Mémoire commune : réglage du dossier de mémoire de Claude Code, et mémoire donnée par le hook aux autres agents. Les
    /// plugins et les choix servent à récrire le contexte du hook.
    /// </summary>
    public void SetMemory(bool enabled, IReadOnlyList<SourcePlugin> plugins, PluginChoices choices)
    {
        var directory = _source.Portable(_source.MemoryDirectory);
        foreach (var claude in Present.OfType<ClaudeLink>())
            JsonSettings.Edit(SettingsOf(claude), root =>
            {
                var current = root[MemorySetting] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
                if (enabled)
                {
                    if (current == directory)
                        return;
                    _state.MemoryDirectory = current;
                    Save();
                    root[MemorySetting] = directory;
                }
                else if (current == directory)
                {
                    root.Remove(MemorySetting);
                    if (_state.MemoryDirectory is { } previous)
                        root[MemorySetting] = previous;
                }
            });
        _state.Memory = enabled;
        if (!enabled)
            _state.MemoryDirectory = null;
        WriteContext(plugins, choices);
        Save();
    }

    private void Save() => JsonFile.Save(_stateFile, _state);
}
