using System.Text.Json;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;
using HAICtor.Core.Sync;
using static HAICtor.Core.Json.JsonText;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>
/// Plugins de la source commune : dépôts clonés sur le poste, lus et corrigés sur place par tous les agents, puis publiés.
/// Une opération à la fois.
/// </summary>
/// <param name="claudeDirectory">Dossier de config de Claude Code, d'où viennent les plugins repris à l'activation.</param>
/// <param name="urlOf">Adresse git d'un dépôt "propriétaire/nom", par défaut sur github.com.</param>
public sealed class CommonPlugins(CommonSource source, PluginDistribution distribution, IGitHubCli github, GitCommand git,
    string claudeDirectory, Func<string, string>? urlOf = null)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Func<string, string> _urlOf = urlOf ?? (repository => $"https://github.com/{repository}.git");
    private readonly Dictionary<string, CheckoutReport> _reports = new(StringComparer.OrdinalIgnoreCase);
    private PluginChoices? _choices;

    public bool IsEnabled => distribution.HasPlugins;

    public bool HasMemory => distribution.HasMemory;

    /// <summary>Choix actuels, relus après une synchronisation (<see cref="SyncAsync"/>).</summary>
    public PluginChoices Choices => _choices ??= PluginChoices.Load(source.ChoicesFile);

    /// <summary>Le fichier des choix a été changé hors de HAICtor (synchronisation, modification à la main).</summary>
    public bool HasReceivedChoices() => _choices is not null && File.Exists(source.ChoicesFile)
        && !File.ReadAllBytes(source.ChoicesFile).AsSpan().SequenceEqual(JsonFile.SyncBytes(_choices));

    /// <summary>Bilan de la dernière mise à jour d'un dépôt, null s'il n'y en a pas eu depuis le démarrage.</summary>
    public CheckoutReport? ReportOf(PluginSource entry) => _reports.GetValueOrDefault(entry.Name);

    private string FolderOf(PluginSource entry) => Path.Combine(source.PluginsDirectory, entry.Name);

    private PluginMarketplace MarketplaceOf(PluginSource entry) => new(FolderOf(entry));

    private PluginCheckout CheckoutOf(PluginSource entry) => new(git, FolderOf(entry), _urlOf(entry.Repository));

    private ExternalCheckout ExternalOf(PluginSource entry, MarketplacePlugin plugin) =>
        new(git, Path.Combine(source.PluginsDirectory, ".external", entry.Name, plugin.Name), plugin.External!);

    private static bool IsInstalled(PluginSource entry, string plugin) =>
        entry.All || entry.Installed.Contains(plugin, StringComparer.OrdinalIgnoreCase);

    /// <summary>Plugins de ce poste : les agents de <paramref name="manager"/>, git et GitHub CLI donnés.</summary>
    public static CommonPlugins Create(AppPaths paths, CommonSourceManager manager, IGitHubCli github, GitCommand git, string claudeDirectory) =>
        new(manager.Source, new PluginDistribution(manager.Source, manager.Agents, Path.Combine(paths.CommonSourceDirectory, "plugins.json")),
            github, git, claudeDirectory);

    /// <summary>
    /// Plugins installés et lisibles. Un dossier sans plugin.json (plugin décrit seulement par sa marketplace) reste géré
    /// par Claude Code. Un nom présent dans deux dépôts est pris dans le premier.
    /// </summary>
    public IReadOnlyList<SourcePlugin> Installed() => InstalledIn(Choices);

    private List<SourcePlugin> InstalledIn(PluginChoices choices) => choices.Sources
        .SelectMany(entry => MarketplaceOf(entry).Plugins()
            .Where(plugin => IsInstalled(entry, plugin.Name))
            .Select(plugin => (Entry: entry, Plugin: plugin, Folder: plugin.External is null ? plugin.Folder : ExternalOf(entry, plugin).Folder)))
        .Where(item => item.Folder is not null && File.Exists(PluginMarketplace.ManifestOf(item.Folder)))
        .Select(item => new SourcePlugin(item.Plugin.Name, item.Entry.Name, item.Folder!, item.Plugin.Description))
        .DistinctBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>Plugins des dépôts connus qui ne sont pas installés.</summary>
    public IReadOnlyList<(PluginSource Source, MarketplacePlugin Plugin)> Available() => Choices.Sources
        .SelectMany(entry => MarketplaceOf(entry).Plugins()
            .Where(plugin => !IsInstalled(entry, plugin.Name) && (plugin.Folder ?? plugin.External as object) is not null)
            .Select(plugin => (entry, plugin)))
        .ToList();

    /// <summary>
    /// Active les plugins de la source : choix reçus d'un autre poste, sinon plugins installés dans Claude Code. Rien n'est
    /// changé chez les agents si un dépôt ne peut pas être cloné. Rend les problèmes à montrer.
    /// </summary>
    public Task<IReadOnlyList<string>> EnableAsync(CancellationToken cancellation = default) => LockedAsync(async () =>
    {
        var known = File.Exists(source.ChoicesFile);
        var choices = known ? PluginChoices.Load(source.ChoicesFile) : ReadClaude();
        foreach (var entry in choices.Sources)
            if (await CheckoutOf(entry).EnsureAsync(cancellation).ConfigureAwait(false) is { } error)
                return [entry.Repository + " : " + error];
        if (!known)
            await CompleteAsync(choices, cancellation).ConfigureAwait(false);
        var problems = await UpdateExternalAsync(choices, cancellation).ConfigureAwait(false);
        if (!known)
            choices.Save(source.ChoicesFile);
        _choices = choices;
        problems.AddRange(distribution.Apply(Installed(), choices));
        return problems;
    }, cancellation);

    /// <summary>Marketplaces GitHub de Claude Code qui ont un plugin installé, avec leurs plugins.</summary>
    private PluginChoices ReadClaude()
    {
        var choices = new PluginChoices();
        foreach (var (marketplace, repository) in Marketplaces(claudeDirectory).Where(e => PluginMarketplace.IsFolderName(e.Key)))
        {
            var installed = Activations().Where(e => e.Key.EndsWith("@" + marketplace, StringComparison.OrdinalIgnoreCase))
                .Select(e => (Name: e.Key[..^(marketplace.Length + 1)], e.Value)).ToList();
            if (installed.Count == 0)
                continue;
            choices.Sources.Add(new PluginSource { Name = marketplace, Repository = repository, Installed = installed.Select(e => e.Name).ToList() });
            choices.DisabledByDefault.AddRange(installed.Where(e => !e.Value).Select(e => e.Name));
        }
        return choices;
    }

    /// <summary>
    /// Dépôt où l'utilisateur publie, ou dont il a tout installé : suivi en entier, un plugin ajouté plus tard arrive
    /// seul. Ce qu'il n'avait pas installé y est désactivé.
    /// </summary>
    private async Task CompleteAsync(PluginChoices choices, CancellationToken cancellation)
    {
        foreach (var entry in choices.Sources)
        {
            var others = MarketplaceOf(entry).Plugins().Select(plugin => plugin.Name)
                .Except(entry.Installed, StringComparer.OrdinalIgnoreCase).ToList();
            if (others.Count > 0 && !await github.CanPushAsync(entry.Repository, cancellation).ConfigureAwait(false))
                continue;
            entry.All = true;
            entry.Installed = [];
            choices.DisabledByDefault.AddRange(others);
        }
    }

    private Dictionary<string, bool> Activations()
    {
        var settings = JsonSettings.Read(Path.Combine(claudeDirectory, "settings.json"));
        return settings["enabledPlugins"] is System.Text.Json.Nodes.JsonObject enabled
            ? enabled.ToDictionary(e => e.Key, e => e.Value?.GetValueKind() == JsonValueKind.True, StringComparer.OrdinalIgnoreCase)
            : [];
    }

    /// <summary>Marketplaces de Claude Code dont la source est un dépôt GitHub : nom vers "propriétaire/nom".</summary>
    public static Dictionary<string, string> Marketplaces(string configDirectory)
    {
        var repositories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (JsonFile.TryReadRoot(Path.Combine(configDirectory, "plugins", "known_marketplaces.json")) is { ValueKind: JsonValueKind.Object } root)
            foreach (var marketplace in root.EnumerateObject())
                if (marketplace.Value.ValueKind == JsonValueKind.Object
                    && marketplace.Value.TryGetProperty("source", out var origin) && origin.ValueKind == JsonValueKind.Object
                    && Text(origin, "source") == "github" && Text(origin, "repo") is { } repository && repository.Contains('/'))
                    repositories[marketplace.Name] = repository;
        return repositories;
    }

    private async Task<List<string>> UpdateExternalAsync(PluginChoices choices, CancellationToken cancellation)
    {
        var problems = new List<string>();
        foreach (var entry in choices.Sources)
            foreach (var plugin in MarketplaceOf(entry).Plugins().Where(plugin => plugin.External is not null && IsInstalled(entry, plugin.Name)))
                if (await ExternalOf(entry, plugin).UpdateAsync(cancellation).ConfigureAwait(false) is { } error)
                    problems.Add(plugin.Name + " : " + error);
        return problems;
    }

    /// <summary>
    /// Publie les modifications locales, récupère celles des dépôts et remet les liens à jour. <paramref name="repository"/> :
    /// ce dépôt seulement. Rend les problèmes à montrer.
    /// </summary>
    public Task<IReadOnlyList<string>> SyncAsync(string? repository = null, CancellationToken cancellation = default) => LockedAsync(async () =>
    {
        if (!IsEnabled)
            return [];
        _choices = null;
        var choices = Choices;
        var problems = new List<string>();
        foreach (var entry in choices.Sources.Where(entry => repository is null || entry.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase)))
        {
            var canPush = github.IsAvailable && await github.CanPushAsync(entry.Repository, cancellation).ConfigureAwait(false);
            var report = await CheckoutOf(entry).SyncAsync(canPush, cancellation).ConfigureAwait(false);
            _reports[entry.Name] = report;
            if (report.Published.Count > 0)
                Log.Info($"Plugins publiés vers {entry.Repository} : {string.Join(", ", report.Published)}");
            if (report.Problem is { } problem)
                problems.Add(entry.Repository + " : " + problem);
        }
        problems.AddRange(await UpdateExternalAsync(choices, cancellation).ConfigureAwait(false));
        problems.AddRange(distribution.Apply(Installed(), choices));
        return problems;
    }, cancellation);

    /// <summary>Change les choix (liste par défaut, projet), les enregistre et les applique aux agents.</summary>
    public Task<IReadOnlyList<string>> ChangeAsync(Action<PluginChoices> change) => LockedAsync(() =>
    {
        change(Choices);
        Choices.Save(source.ChoicesFile);
        return Task.FromResult(distribution.Apply(Installed(), Choices));
    });

    /// <summary>Active ou désactive un plugin, par défaut ou dans un projet (qui prend alors sa propre liste).</summary>
    public Task<IReadOnlyList<string>> SetActiveAsync(string plugin, string? project, bool active) => ChangeAsync(choices =>
    {
        if (project is not null && !choices.Projects.ContainsKey(project))
            choices.Projects[project] = Installed().Select(p => p.Name).Where(choices.IsActiveByDefault).ToList();
        var list = project is null ? choices.DisabledByDefault : choices.Projects[project];
        list.RemoveAll(name => name.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        if (active == (project is not null))
            list.Add(plugin);
    });

    /// <summary>Ajoute un dépôt GitHub de plugins, sans rien en installer sauf si le compte peut y publier.</summary>
    public Task<IReadOnlyList<string>> AddSourceAsync(string repository, CancellationToken cancellation = default) => LockedAsync(async () =>
    {
        var name = repository.Replace('/', '-');
        if (Choices.Sources.Exists(entry => entry.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase)))
            return [];
        var entry = new PluginSource { Name = name, Repository = repository };
        if (await CheckoutOf(entry).EnsureAsync(cancellation).ConfigureAwait(false) is { } error)
            return [repository + " : " + error];
        if (!MarketplaceOf(entry).Exists)
        {
            GitCommand.DeleteClone(FolderOf(entry));
            return [Localizer.Instance.Format("{0} does not contain a plugin catalog (.claude-plugin/marketplace.json).", repository)];
        }
        entry.All = github.IsAvailable && await github.CanPushAsync(repository, cancellation).ConfigureAwait(false);
        Choices.Sources.Add(entry);
        Choices.Save(source.ChoicesFile);
        return distribution.Apply(Installed(), Choices);
    }, cancellation);

    /// <summary>Installe ou retire un plugin d'un dépôt qui n'est pas suivi en entier.</summary>
    public Task<IReadOnlyList<string>> InstallAsync(string sourceName, string plugin, bool install, CancellationToken cancellation = default) => LockedAsync(async () =>
    {
        var entry = Choices.Sources.Single(e => e.Name == sourceName);
        entry.Installed.RemoveAll(name => name.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        if (install)
            entry.Installed.Add(plugin);
        var problems = await UpdateExternalAsync(Choices, cancellation).ConfigureAwait(false);
        if (install && !Installed().Any(p => p.Name.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
        {
            entry.Installed.Remove(plugin);
            problems.Add(Localizer.Instance.Format("{0} cannot be shared between the agents: install it in Claude Code.", plugin));
            return problems;
        }
        Choices.Save(source.ChoicesFile);
        problems.AddRange(distribution.Apply(Installed(), Choices));
        return problems;
    }, cancellation);

    /// <summary>Dépôt d'un plugin lié dans le dossier de Claude Code, null s'il ne vient pas de la source.</summary>
    public string? RepositoryOf(string plugin) => IsEnabled && Installed().FirstOrDefault(p => p.Name == plugin) is { } installed
        ? Choices.Sources.Find(entry => entry.Name == installed.Source)?.Repository
        : null;

    /// <summary>Rend les plugins à Claude Code et retire les liens. Les clones et les choix restent.</summary>
    public Task DisableAsync() => LockedAsync(() =>
    {
        distribution.WithdrawPlugins();
        return Task.FromResult<IReadOnlyList<string>>([]);
    });

    public Task SetMemoryAsync(bool enabled) => LockedAsync(() =>
    {
        distribution.SetMemory(enabled, IsEnabled ? Installed() : [], IsEnabled ? Choices : new PluginChoices());
        return Task.FromResult<IReadOnlyList<string>>([]);
    });

    private async Task<IReadOnlyList<string>> LockedAsync(Func<Task<IReadOnlyList<string>>> operation, CancellationToken cancellation = default)
    {
        await _lock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // Hors du fil de l'interface : git, liens et lecture des plugins.
            return await Task.Run(operation, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }
}
