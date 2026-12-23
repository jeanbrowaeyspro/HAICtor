using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Storage;
using HAICtor.Core.Sync;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>Bilan d'un dépôt : plugins publiés, et problème à montrer (déjà traduit), null si tout est à jour.</summary>
public sealed record CheckoutReport(IReadOnlyList<string> Published, string? Problem = null)
{
    public static CheckoutReport Failed(string problem) => new([], problem);
}

/// <summary>
/// Clone d'un dépôt de plugins où les agents lisent et corrigent les skills sur place. Contrairement au clone de la
/// synchronisation, rien de local n'y est jamais abandonné : une modification est publiée, ou gardée et signalée.
/// </summary>
/// <param name="url">Adresse du dépôt pour git.</param>
public sealed class PluginCheckout(GitCommand git, string directory, string url)
{
    private const string CatalogPath = ".claude-plugin/marketplace.json";

    public PluginMarketplace Marketplace { get; } = new(directory);

    /// <summary>Clone le dépôt s'il manque. Rend le message d'erreur, null si le clone est là.</summary>
    public async Task<string?> EnsureAsync(CancellationToken cancellation = default)
    {
        if (Directory.Exists(Path.Combine(directory, ".git")))
            return null;
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            return Localizer.Instance.Format("{0} already exists and is not a git repository.", directory);
        Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
        // Clone fait à côté puis déplacé : une interruption ne laisse pas un dépôt incomplet à la place attendue.
        var partial = directory + ".partial";
        GitCommand.DeleteClone(partial);
        var clone = await git.RunAsync(null, ["clone", "--quiet", url, partial], cancellation).ConfigureAwait(false);
        if (!clone.Succeeded)
        {
            GitCommand.DeleteClone(partial);
            return clone.FailureMessage("git");
        }
        if (Directory.Exists(directory))
            Directory.Delete(directory);
        Directory.Move(partial, directory);
        return null;
    }

    /// <summary>
    /// Enregistre les modifications locales, récupère celles du dépôt, augmente la version des plugins modifiés puis
    /// envoie. Sans droit d'envoi : récupère seulement, une modification locale est gardée et signalée.
    /// </summary>
    public async Task<CheckoutReport> SyncAsync(bool canPush, CancellationToken cancellation = default)
    {
        var tr = Localizer.Instance;
        if (await EnsureAsync(cancellation).ConfigureAwait(false) is { } missing)
            return CheckoutReport.Failed(missing);
        var branch = (await RunAsync(["symbolic-ref", "--short", "HEAD"]).ConfigureAwait(false)).Output.Trim();
        var remote = "origin/" + branch;

        if (canPush && await SaveLocalAsync().ConfigureAwait(false) is { } refused)
            return CheckoutReport.Failed(refused);
        var fetch = await RunAsync(["fetch", "--quiet", "--prune", "origin"]).ConfigureAwait(false);
        if (!fetch.Succeeded)
            return CheckoutReport.Failed(fetch.FailureMessage("git"));

        if (!canPush)
        {
            var modified = (await RunAsync(["status", "--porcelain"]).ConfigureAwait(false)).Output.Trim().Length > 0;
            var merge = await RunAsync(["merge", "--quiet", "--ff-only", remote]).ConfigureAwait(false);
            return new CheckoutReport([], modified || !merge.Succeeded
                ? tr["Modified on this computer, but your account cannot publish to this repository. The changes are kept here."]
                : null);
        }

        var rebase = await RunAsync(["rebase", "--quiet", remote]).ConfigureAwait(false);
        if (!rebase.Succeeded)
        {
            await RunAsync(["rebase", "--abort"]).ConfigureAwait(false);
            return CheckoutReport.Failed(tr.Format("The same lines were modified on this computer and in the repository. Nothing is published until they are merged in {0}.", directory));
        }
        var changed = await ChangedPluginsAsync(remote).ConfigureAwait(false);
        foreach (var (name, folder) in changed)
            if (await VersionAtAsync(remote, folder).ConfigureAwait(false) is { } published
                && File.Exists(PluginMarketplace.ManifestOf(folder))
                && PluginMarketplace.VersionOf(File.ReadAllText(PluginMarketplace.ManifestOf(folder))) == published)
                Marketplace.RaiseVersion(folder, name);
        if (await CommitAsync(Message(changed.Select(plugin => plugin.Name))).ConfigureAwait(false) is { } failed)
            return CheckoutReport.Failed(failed);
        var ahead = (await RunAsync(["rev-list", "--count", remote + "..HEAD"]).ConfigureAwait(false)).Output.Trim();
        if (ahead == "0")
            return new CheckoutReport([]);
        var push = await RunAsync(["push", "--quiet", "origin", "HEAD"]).ConfigureAwait(false);
        return push.Succeeded
            ? new CheckoutReport(changed.Select(plugin => plugin.Name).ToList())
            : CheckoutReport.Failed(push.FailureMessage("git"));

        Task<ProcessResult> RunAsync(IEnumerable<string> arguments) => git.RunAsync(directory, arguments, cancellation);

        async Task<IReadOnlyList<string>> NamesAsync(params string[] arguments) =>
            (await RunAsync(["diff", "--name-only", "--no-renames", "-z", .. arguments]).ConfigureAwait(false)).Output
                .Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Modifications locales enregistrées dans le clone, sauf si un fichier contient une clé ou un jeton.
        async Task<string?> SaveLocalAsync()
        {
            var add = await RunAsync(["add", "--all"]).ConfigureAwait(false);
            if (!add.Succeeded)
                return add.FailureMessage("git");
            var files = await NamesAsync("--cached").ConfigureAwait(false);
            var secrets = files.Where(file => IsSecret(Path.Combine(directory, file.Replace('/', '\\')))).ToList();
            if (secrets.Count == 0)
                return await CommitAsync(Message(PluginsOf(files).Select(plugin => plugin.Name))).ConfigureAwait(false);
            await RunAsync(["reset", "--quiet"]).ConfigureAwait(false);
            return tr["Not synchronized, a key or a token was found:"] + " " + string.Join(", ", secrets);
        }

        async Task<string?> CommitAsync(string message)
        {
            await RunAsync(["add", "--all"]).ConfigureAwait(false);
            if ((await NamesAsync("--cached").ConfigureAwait(false)).Count == 0)
                return null;
            var commit = await RunAsync(["commit", "--quiet", "--message", message]).ConfigureAwait(false);
            return commit.Succeeded ? null : commit.FailureMessage("git");
        }

        async Task<IReadOnlyList<(string Name, string Folder)>> ChangedPluginsAsync(string since) =>
            PluginsOf(await NamesAsync(since, "HEAD").ConfigureAwait(false));

        // Version publiée d'un plugin, null pour un plugin nouveau : la sienne part telle quelle.
        async Task<string?> VersionAtAsync(string reference, string folder)
        {
            var show = await RunAsync(["show", reference + ":" + Relative(PluginMarketplace.ManifestOf(folder))]).ConfigureAwait(false);
            return show.Succeeded ? PluginMarketplace.VersionOf(show.Output) : null;
        }
    }

    private static string Message(IEnumerable<string> plugins) =>
        "HAICtor : " + (string.Join(", ", plugins) is { Length: > 0 } names ? names : CatalogPath);

    private static bool IsSecret(string file) => File.Exists(file) && SecretScanner.IsSecret(file, File.ReadAllBytes(file));

    private string Relative(string path) => Path.GetRelativePath(directory, path).Replace('\\', '/');

    /// <summary>Plugins du catalogue qui contiennent un des fichiers (chemins relatifs au dépôt).</summary>
    private List<(string Name, string Folder)> PluginsOf(IReadOnlyList<string> files) => Marketplace.Plugins()
        .Where(plugin => plugin.Folder is not null)
        .Select(plugin => (plugin.Name, Folder: plugin.Folder!))
        .Where(plugin => files.Any(file => file.StartsWith(Relative(plugin.Folder) + "/", StringComparison.OrdinalIgnoreCase)))
        .ToList();
}

/// <summary>Plugin de tiers rangé dans son propre dépôt : copie en lecture seule de l'état demandé par sa marketplace.</summary>
public sealed class ExternalCheckout(GitCommand git, string directory, ExternalPlugin plugin)
{
    private string MarkFile => directory + ".json";

    /// <summary>Dossier du plugin s'il est déjà récupéré, null sinon.</summary>
    public string? Folder => PluginMarketplace.Inside(directory, plugin.Path ?? ".");

    /// <summary>Récupère l'état demandé s'il a changé. Rend le message d'erreur, null en cas de réussite.</summary>
    public async Task<string?> UpdateAsync(CancellationToken cancellation = default)
    {
        // Un état désigné par une empreinte ne change pas : rien à relire.
        if (plugin.Reference is { Length: 40 } && Folder is not null && JsonFile.TryReadRoot(MarkFile)?.GetRawText() == Mark())
            return null;
        var partial = directory + ".partial";
        GitCommand.DeleteClone(partial);
        Directory.CreateDirectory(partial);
        string[][] steps =
        [
            ["init", "--quiet"],
            ["fetch", "--quiet", "--depth", "1", plugin.Url, plugin.Reference ?? "HEAD"],
            ["checkout", "--quiet", "FETCH_HEAD"],
        ];
        foreach (var step in steps)
        {
            var result = await git.RunAsync(partial, step, cancellation).ConfigureAwait(false);
            if (result.Succeeded)
                continue;
            GitCommand.DeleteClone(partial);
            return result.FailureMessage("git");
        }
        GitCommand.DeleteClone(directory);
        Directory.Move(partial, directory);
        await File.WriteAllTextAsync(MarkFile, Mark(), cancellation).ConfigureAwait(false);
        return null;
    }

    private string Mark() => System.Text.Json.JsonSerializer.Serialize(new { plugin.Url, plugin.Reference });
}
