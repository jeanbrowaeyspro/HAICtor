using HAICtor.Core.Chat.Input;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers.Common.Plugins;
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
public sealed class PluginRepository(IGitHubCli github, Func<string, string?, ISyncRepository> clone, IClaudeExtensions claude)
{
    private readonly Dictionary<string, bool> _pushable = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private string? _account;
    private string? _lastAccount;
    private DateTime _accountRead = DateTime.MinValue;

    /// <summary>Instance de l'application, null tant qu'elle n'est pas créée (tests, démarrage).</summary>
    public static PluginRepository? Current { get; set; }

    /// <summary>Plugins de la source commune des agents : leurs commandes s'écrivent sur place, null sans source.</summary>
    public CommonPlugins? Shared { get; set; }

    private static bool IsShared(string marketplace) => marketplace == SlashCommandCatalog.LinkedMarketplace;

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
            var repositories = CommonPlugins.Marketplaces(configDirectory);
            var targets = new List<PluginTarget>();
            foreach (var (name, marketplace, folder) in SlashCommandCatalog.EnabledPlugins(configDirectory, projectDirectory))
                if ((IsShared(marketplace) ? Shared?.RepositoryOf(name) : repositories.GetValueOrDefault(marketplace)) is { } repository && await CanPushAsync(account, repository, cancellation).ConfigureAwait(false))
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

    /// <summary>
    /// Applique <paramref name="change"/> au dossier commands du plugin dans la copie de travail (il rend null, ou le
    /// message d'erreur), augmente la version du plugin, enregistre et envoie, puis met à jour le plugin installé.
    /// </summary>
    public async Task<CommandResult> ChangeAsync(PluginTarget target, Func<string, string?> change, string message, CancellationToken cancellation = default)
    {
        if (IsShared(target.Marketplace))
            return await ChangeSharedAsync(target, change, cancellation).ConfigureAwait(false);
        var tr = Localizer.Instance;
        await _lock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var repository = clone(target.Repository, _account);
            var update = await repository.UpdateAsync(target.Repository, cancellation).ConfigureAwait(false);
            if (!update.Succeeded)
                return CommandResult.Failed(tr.Format("The plugin repository {0} could not be updated: {1}", target.Repository, update.Error ?? ""));
            if (new PluginMarketplace(repository.Directory).FolderOf(target.Plugin) is not { } folder)
                return CommandResult.Failed(tr.Format("The plugin {0} was not found in its repository.", target.Plugin));

            string? error;
            try
            {
                error = change(Path.Combine(folder, "commands")) ?? (new PluginMarketplace(repository.Directory).RaiseVersion(folder, target.Plugin) ? null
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

    /// <summary>Plugin de la source commune : modifié là où les agents le lisent, puis publié avec le reste du dépôt.</summary>
    private async Task<CommandResult> ChangeSharedAsync(PluginTarget target, Func<string, string?> change, CancellationToken cancellation)
    {
        var tr = Localizer.Instance;
        try
        {
            if (change(Path.Combine(target.InstallFolder, "commands")) is { } error)
                return CommandResult.Failed(error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandResult.Failed(tr["The command file could not be written."]);
        }
        var problems = Shared is null ? [] : await Shared.SyncAsync(target.Repository, cancellation).ConfigureAwait(false);
        return problems.Count == 0
            ? CommandResult.Ok
            : new CommandResult(true, tr.Format("The command is saved on this computer, but could not be published: {0}", string.Join(" ", problems)));
    }
}
