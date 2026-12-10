using HAICtor.Core.Storage;
using System.Text.Json;
using static HAICtor.Core.Json.JsonText;
using System.Text.RegularExpressions;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Sync;

namespace HAICtor.Core.Chat.QuickActions;

/// <summary>Plugin installé dont le dépôt GitHub de la marketplace accepte un envoi du compte connecté.</summary>
/// <param name="Repository">Dépôt de la marketplace, "propriétaire/nom".</param>
/// <param name="InstallFolder">Dossier d'installation du plugin (copie gérée par Claude Code).</param>
public sealed record PluginTarget(string Plugin, string Marketplace, string Repository, string InstallFolder)
{
    /// <summary>Identifiant de Claude Code, "plugin@marketplace".</summary>
    public string Id => Plugin + "@" + Marketplace;
}

/// <summary>Résultat d'une opération sur une commande : réussite, et message à montrer (erreur, ou rappel en fin).</summary>
public sealed record CommandResult(bool Succeeded, string? Message = null)
{
    public static readonly CommandResult Ok = new(true);

    public static CommandResult Failed(string message) => new(false, message);
}

/// <summary>
/// Écriture des commandes dans le dépôt GitHub d'un plugin : copie de travail propre à HAICtor, ramenée à jour avant chaque
/// écriture, version du plugin augmentée, envoi, puis mise à jour de la marketplace et du plugin par Claude Code. Un
/// échec annule tout dans la copie de travail. Les droits d'envoi sont lus par GitHub CLI et gardés pour la session.
/// </summary>
/// <param name="clone">Copie de travail d'un dépôt "propriétaire/nom", pour le compte donné.</param>
public sealed partial class PluginRepository(IGitHubCli github, Func<string, string?, ISyncRepository> clone, IClaudeExtensions claude)
{
    private readonly Dictionary<string, bool> _pushable = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private string? _account;
    private string? _lastAccount;
    private DateTime _accountRead = DateTime.MinValue;

    /// <summary>Instance de l'application, null tant qu'elle n'est pas créée (tests, démarrage).</summary>
    public static PluginRepository? Current { get; set; }

    /// <summary>
    /// Plugins installés et activés dont le dépôt de marketplace (source GitHub) accepte un envoi du compte connecté.
    /// Vide sans compte GitHub.
    /// </summary>
    public async Task<IReadOnlyList<PluginTarget>> WritableAsync(string configDirectory, string? projectDirectory, CancellationToken cancellation = default)
    {
        if (!github.IsAvailable)
            return [];
        // Une lecture à la fois : une seconde (menu puis formulaire aussitôt) attend le compte au lieu de le voir absent.
        await _readLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // Compte relu au plus une fois par minute : le menu des actions rapides et le formulaire n'attendent pas gh.
            if (DateTime.UtcNow - _accountRead > TimeSpan.FromMinutes(1))
            {
                _accountRead = DateTime.UtcNow;
                _lastAccount = await github.AccountAsync(cancellation).ConfigureAwait(false);
            }
            if (_lastAccount is not { } account)
                return [];
            var repositories = MarketplaceRepositories(configDirectory);
            var targets = new List<PluginTarget>();
            foreach (var (name, marketplace, folder) in SlashCommandCatalog.EnabledPlugins(configDirectory, projectDirectory))
                if (repositories.GetValueOrDefault(marketplace) is { } repository && await CanPushAsync(account, repository, cancellation).ConfigureAwait(false))
                    targets.Add(new PluginTarget(name, marketplace, repository, folder));
            return targets.OrderBy(target => target.Plugin, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally
        {
            _readLock.Release();
        }
    }

    private async Task<bool> CanPushAsync(string account, string repository, CancellationToken cancellation)
    {
        if (_account != account)
        {
            _pushable.Clear();
            _account = account;
        }
        if (!_pushable.TryGetValue(repository, out var pushable))
            _pushable[repository] = pushable = await github.CanPushAsync(repository, cancellation).ConfigureAwait(false);
        return pushable;
    }

    /// <summary>Marketplaces installées dont la source est un dépôt GitHub : nom vers "propriétaire/nom".</summary>
    private static Dictionary<string, string> MarketplaceRepositories(string configDirectory)
    {
        var repositories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (JsonFile.TryReadRoot(Path.Combine(configDirectory, "plugins", "known_marketplaces.json")) is { ValueKind: JsonValueKind.Object } root)
            foreach (var marketplace in root.EnumerateObject())
                if (marketplace.Value.ValueKind == JsonValueKind.Object
                    && marketplace.Value.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object
                    && Text(source, "source") == "github" && Text(source, "repo") is { } repository && repository.Contains('/'))
                    repositories[marketplace.Name] = repository;
        return repositories;
    }


    /// <summary>
    /// Applique <paramref name="change"/> au dossier commands du plugin dans la copie de travail (il rend null, ou le
    /// message d'erreur), augmente la version du plugin, enregistre et envoie, puis met à jour le plugin installé.
    /// </summary>
    public async Task<CommandResult> ChangeAsync(PluginTarget target, Func<string, string?> change, string message, CancellationToken cancellation = default)
    {
        var tr = Localizer.Instance;
        await _lock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var repository = clone(target.Repository, _account);
            var update = await repository.UpdateAsync(target.Repository, cancellation).ConfigureAwait(false);
            if (!update.Succeeded)
                return CommandResult.Failed(tr.Format("The plugin repository {0} could not be updated: {1}", target.Repository, update.Error ?? ""));
            if (PluginFolder(repository.Directory, target.Plugin) is not { } folder)
                return CommandResult.Failed(tr.Format("The plugin {0} was not found in its repository.", target.Plugin));

            string? error;
            try
            {
                error = change(Path.Combine(folder, "commands")) ?? (RaiseVersion(repository.Directory, folder, target.Plugin) ? null
                    : tr.Format("The version of the plugin {0} could not be raised.", target.Plugin));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = tr["The command file could not be written."];
            }
            var publish = error is null ? await repository.PublishAsync(message, cancellation).ConfigureAwait(false) : null;
            if (error is not null || publish is { Succeeded: false })
            {
                await repository.DiscardAsync(cancellation).ConfigureAwait(false);
                return CommandResult.Failed(error ?? tr.Format("The plugin could not be published: {0}", publish!.Error ?? ""));
            }

            var updated = claude.IsAvailable
                && (await claude.RunAsync(["plugin", "marketplace", "update", target.Marketplace], cancellation).ConfigureAwait(false)).Succeeded
                && (await claude.RunAsync(["plugin", "update", target.Id], cancellation).ConfigureAwait(false)).Succeeded;
            return updated
                ? CommandResult.Ok
                : new CommandResult(true, tr["The command is published, but the installed plugin could not be updated. Update it from the Extensions tab."]);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Dossier du plugin dans le dépôt, d'après sa source dans .claude-plugin\marketplace.json.</summary>
    private static string? PluginFolder(string repository, string plugin)
    {
        if (JsonFile.TryReadRoot(Path.Combine(repository, ".claude-plugin", "marketplace.json")) is not { } root
            || !root.TryGetProperty("plugins", out var plugins) || plugins.ValueKind != JsonValueKind.Array)
            return null;
        var entry = plugins.EnumerateArray().FirstOrDefault(p => p.ValueKind == JsonValueKind.Object && Text(p, "name") == plugin);
        if (entry.ValueKind != JsonValueKind.Object || Text(entry, "source") is not { } source)
            return null;
        var pluginRoot = root.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object ? Text(metadata, "pluginRoot") : null;
        var relative = source.StartsWith('.') || pluginRoot is null ? source : Path.Combine(pluginRoot, source);
        var folder = Path.GetFullPath(Path.Combine(repository, relative));
        var inside = folder.StartsWith(Path.GetFullPath(repository).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        return inside && Directory.Exists(folder) ? folder : null;
    }

    /// <summary>
    /// Version du plugin augmentée du dernier chiffre dans plugin.json, et dans l'entrée du plugin de marketplace.json
    /// si elle y figure. Faux si plugin.json n'a pas de version reconnue.
    /// </summary>
    private static bool RaiseVersion(string repository, string folder, string plugin)
    {
        var manifest = Path.Combine(folder, ".claude-plugin", "plugin.json");
        if (!File.Exists(manifest) || !Raise(manifest, out var from, out var to))
            return false;
        var marketplace = Path.Combine(repository, ".claude-plugin", "marketplace.json");
        var text = File.ReadAllText(marketplace);
        var entry = Regex.Match(text, "\"name\"\\s*:\\s*\"" + Regex.Escape(plugin) + "\"");
        if (entry.Success)
        {
            var next = text.IndexOf("\"name\"", entry.Index + entry.Length, StringComparison.Ordinal);
            var end = next < 0 ? text.Length : next;
            var version = VersionPattern().Match(text[..end], entry.Index);
            if (version.Success && version.Groups[1].Value == from)
                File.WriteAllText(marketplace, text[..version.Groups[1].Index] + to + text[(version.Groups[1].Index + version.Groups[1].Length)..]);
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
}
