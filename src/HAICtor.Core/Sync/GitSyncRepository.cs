using HAICtor.Core.Prerequisites;

namespace HAICtor.Core.Sync;

/// <summary>
/// Clone de travail géré par git. L'identification passe par GitHub CLI (assistant d'identification
/// "gh auth git-credential" donné à chaque commande) : aucun jeton n'est écrit dans le clone ni dans HAICtor. Aucune
/// question n'est posée dans une console : une identification manquante fait échouer la commande.
/// </summary>
/// <param name="git">Chemin complet de git.</param>
/// <param name="gh">Chemin complet de GitHub CLI, null pour ne pas l'utiliser (dépôt local des tests).</param>
/// <param name="account">Compte GitHub connecté, pour l'auteur des enregistrements.</param>
/// <param name="remoteUrl">Adresse du dépôt "propriétaire/nom", par défaut sur github.com.</param>
public sealed class GitSyncRepository(
    IProcessRunner runner,
    string directory,
    string git,
    string? gh,
    Func<string?> account,
    string? pathVariable = null,
    Func<string, string>? remoteUrl = null) : ISyncRepository
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
        ["GH_PROMPT_DISABLED"] = "1",
    };

    private readonly Func<string, string> _remoteUrl = remoteUrl ?? (r => $"https://github.com/{r}.git");

    public string Directory => directory;

    public async Task<RepositoryResult> UpdateAsync(string repository, CancellationToken cancellation = default)
    {
        var url = _remoteUrl(repository);
        if (System.IO.Directory.Exists(Path.Combine(directory, ".git")))
        {
            var origin = await GitAsync(["remote", "get-url", "origin"], cancellation).ConfigureAwait(false);
            if (origin.Succeeded && origin.Output.Trim() == url)
                return await FetchAsync(cancellation).ConfigureAwait(false);
        }
        DeleteClone();
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(directory))!);
        var clone = await RunAsync(["clone", "--quiet", url, directory], withDirectory: false, cancellation).ConfigureAwait(false);
        if (!clone.Succeeded)
            return Failure(clone);
        if (await HasHeadAsync(cancellation).ConfigureAwait(false))
            return RepositoryResult.Ok;
        // Dépôt vide, ou branche par défaut absente : la branche de travail est main, reprise du dépôt si elle y existe.
        await GitAsync(["symbolic-ref", "HEAD", "refs/heads/main"], cancellation).ConfigureAwait(false);
        return await RemoteBranchAsync(cancellation).ConfigureAwait(false) is { } remote
            ? Result(await GitAsync(["reset", "--quiet", "--hard", remote], cancellation).ConfigureAwait(false))
            : RepositoryResult.Ok;
    }

    /// <summary>
    /// Récupère le dépôt et y replace les enregistrements locaux non encore envoyés. S'ils ne s'appliquent pas, le clone
    /// reprend l'état du dépôt : les fichiers locaux, eux, ne bougent pas et le plan de synchronisation signale le conflit.
    /// </summary>
    private async Task<RepositoryResult> FetchAsync(CancellationToken cancellation)
    {
        var fetch = await GitAsync(["fetch", "--quiet", "--prune", "origin"], cancellation).ConfigureAwait(false);
        if (!fetch.Succeeded)
            return Failure(fetch);
        if (await RemoteBranchAsync(cancellation).ConfigureAwait(false) is not { } remote)
            return RepositoryResult.Ok;
        if (!await HasHeadAsync(cancellation).ConfigureAwait(false))
            return Result(await GitAsync(["reset", "--quiet", "--hard", remote], cancellation).ConfigureAwait(false));
        var rebase = await GitAsync(["rebase", "--quiet", remote], cancellation).ConfigureAwait(false);
        if (rebase.Succeeded)
            return RepositoryResult.Ok;
        await GitAsync(["rebase", "--abort"], cancellation).ConfigureAwait(false);
        return Result(await GitAsync(["reset", "--quiet", "--hard", remote], cancellation).ConfigureAwait(false));
    }

    public async Task<RepositoryResult> PublishAsync(string message, CancellationToken cancellation = default)
    {
        var add = await GitAsync(["add", "--all"], cancellation).ConfigureAwait(false);
        if (!add.Succeeded)
            return Failure(add);
        var status = await GitAsync(["status", "--porcelain"], cancellation).ConfigureAwait(false);
        var committed = false;
        if (status.Succeeded && status.Output.Trim().Length > 0)
        {
            var commit = await GitAsync(["commit", "--quiet", "--message", message], cancellation).ConfigureAwait(false);
            if (!commit.Succeeded)
                return Failure(commit);
            committed = true;
        }
        if (!committed && !await AheadAsync(cancellation).ConfigureAwait(false))
            return RepositoryResult.Ok;
        return Result(await GitAsync(["push", "--quiet", "--set-upstream", "origin", "HEAD"], cancellation).ConfigureAwait(false));
    }

    public async Task DiscardAsync(CancellationToken cancellation = default)
    {
        if (await RemoteBranchAsync(cancellation).ConfigureAwait(false) is { } remote
            && (await GitAsync(["reset", "--quiet", "--hard", remote], cancellation).ConfigureAwait(false)).Succeeded)
        {
            await GitAsync(["clean", "--quiet", "-fd"], cancellation).ConfigureAwait(false);
            return;
        }
        DeleteClone();
    }

    /// <summary>Enregistrements locaux pas encore envoyés.</summary>
    private async Task<bool> AheadAsync(CancellationToken cancellation)
    {
        if (!await HasHeadAsync(cancellation).ConfigureAwait(false))
            return false;
        if (await RemoteBranchAsync(cancellation).ConfigureAwait(false) is not { } remote)
            return true;
        var count = await GitAsync(["rev-list", "--count", $"{remote}..HEAD"], cancellation).ConfigureAwait(false);
        return !count.Succeeded || count.Output.Trim() != "0";
    }

    /// <summary>Branche distante qui correspond à la branche courante ("origin/main"), null si elle n'existe pas encore.</summary>
    private async Task<string?> RemoteBranchAsync(CancellationToken cancellation)
    {
        var branch = await GitAsync(["symbolic-ref", "--short", "HEAD"], cancellation).ConfigureAwait(false);
        if (!branch.Succeeded)
            return null;
        var remote = "origin/" + branch.Output.Trim();
        var exists = await GitAsync(["rev-parse", "--verify", "--quiet", "refs/remotes/" + remote], cancellation).ConfigureAwait(false);
        return exists.Succeeded ? remote : null;
    }

    private Task<ProcessResult> GitAsync(IEnumerable<string> arguments, CancellationToken cancellation) =>
        RunAsync(arguments, withDirectory: true, cancellation);

    private Task<ProcessResult> RunAsync(IEnumerable<string> arguments, bool withDirectory, CancellationToken cancellation)
    {
        var login = account();
        var options = new List<string>();
        if (withDirectory)
            options.AddRange(["-C", directory]);
        options.AddRange(["-c", "core.autocrlf=false", "-c", "core.quotepath=false"]);
        options.AddRange(["-c", $"user.name={login ?? "HAICtor"}", "-c", $"user.email={login ?? "haictor"}@users.noreply.github.com"]);
        if (gh is not null)
            options.AddRange(["-c", "credential.helper=", "-c", $"credential.helper=!'{gh.Replace('\\', '/')}' auth git-credential"]);
        var request = new ProcessRequest(git, CommandLine.Join(options.Concat(arguments)), Timeout, pathVariable, IncludeErrors: false, Variables);
        return runner.RunAsync(request, cancellation: cancellation);
    }

    private static RepositoryResult Result(ProcessResult result) => result.Succeeded ? RepositoryResult.Ok : Failure(result);

    private static RepositoryResult Failure(ProcessResult result) => RepositoryResult.Failed(result.FailureMessage("git"));

    private async Task<bool> HasHeadAsync(CancellationToken cancellation) =>
        (await GitAsync(["rev-parse", "--verify", "--quiet", "HEAD"], cancellation).ConfigureAwait(false)).Succeeded;


    /// <summary>Supprime le clone (les fichiers de git sont en lecture seule).</summary>
    private void DeleteClone()
    {
        if (!System.IO.Directory.Exists(directory))
            return;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories))
            file.Attributes = FileAttributes.Normal;
        System.IO.Directory.Delete(directory, recursive: true);
    }
}
