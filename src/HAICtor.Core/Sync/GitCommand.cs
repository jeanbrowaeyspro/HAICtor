using HAICtor.Core.Prerequisites;

namespace HAICtor.Core.Sync;

/// <summary>
/// Commandes git sans fenêtre. L'identification passe par GitHub CLI (assistant d'identification
/// "gh auth git-credential" donné à chaque commande) : aucun jeton n'est écrit dans un clone ni dans HAICtor. Aucune
/// question n'est posée dans une console : une identification manquante fait échouer la commande.
/// </summary>
/// <param name="git">Chemin complet de git.</param>
/// <param name="gh">Chemin complet de GitHub CLI, null pour ne pas l'utiliser (dépôt local des tests).</param>
/// <param name="account">Compte GitHub connecté, pour l'auteur des enregistrements.</param>
public sealed class GitCommand(IProcessRunner runner, string git, string? gh, Func<string?> account, string? pathVariable = null)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
        ["GH_PROMPT_DISABLED"] = "1",
    };

    /// <param name="directory">Clone où lancer la commande, null hors d'un clone.</param>
    public Task<ProcessResult> RunAsync(string? directory, IEnumerable<string> arguments, CancellationToken cancellation = default)
    {
        var login = account();
        var options = new List<string>();
        if (directory is not null)
            options.AddRange(["-C", directory]);
        options.AddRange(["-c", "core.autocrlf=false", "-c", "core.quotepath=false"]);
        options.AddRange(["-c", $"user.name={login ?? "HAICtor"}", "-c", $"user.email={login ?? "haictor"}@users.noreply.github.com"]);
        if (gh is not null)
            options.AddRange(["-c", "credential.helper=", "-c", $"credential.helper=!'{gh.Replace('\\', '/')}' auth git-credential"]);
        var request = new ProcessRequest(git, CommandLine.Join(options.Concat(arguments)), Timeout, pathVariable, IncludeErrors: false, Variables);
        return runner.RunAsync(request, cancellation: cancellation);
    }

    /// <summary>Supprime un clone (les fichiers de git sont en lecture seule).</summary>
    public static void DeleteClone(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories))
            file.Attributes = FileAttributes.Normal;
        Directory.Delete(directory, recursive: true);
    }
}
