using System.Text.RegularExpressions;
using HAICtor.Core.Prerequisites;

namespace HAICtor.Core.Sync;

/// <summary>Échec d'une commande de GitHub CLI, avec son message.</summary>
public sealed class GitHubCliException(string message) : Exception(message);

/// <summary>Connexion à GitHub et dépôts du compte, par GitHub CLI. Remplacé par un faux dans les tests.</summary>
public interface IGitHubCli
{
    /// <summary>GitHub CLI est installé.</summary>
    bool IsAvailable { get; }

    /// <summary>Compte connecté à github.com, null si aucun.</summary>
    Task<string?> AccountAsync(CancellationToken cancellation = default);

    /// <summary>
    /// Connexion par le navigateur : <paramref name="onCode"/> reçoit le code à saisir sur github.com/login/device.
    /// Rend le compte connecté.
    /// </summary>
    Task<string> LoginAsync(Action<string> onCode, CancellationToken cancellation = default);

    Task LogoutAsync(string account, CancellationToken cancellation = default);

    /// <summary>Dépôts privés du compte, "propriétaire/nom".</summary>
    Task<IReadOnlyList<string>> PrivateRepositoriesAsync(CancellationToken cancellation = default);

    /// <summary>Crée un dépôt privé ; rend "propriétaire/nom".</summary>
    Task<string> CreatePrivateRepositoryAsync(string name, CancellationToken cancellation = default);

    /// <summary>Le compte connecté peut pousser sur le dépôt "propriétaire/nom" ; faux s'il ne le peut pas ou en cas d'échec.</summary>
    Task<bool> CanPushAsync(string repository, CancellationToken cancellation = default);
}

/// <summary>
/// GitHub CLI lancé sans fenêtre. Le jeton reste dans le stockage de gh, HAICtor ne le lit jamais.
/// </summary>
public sealed partial class GitHubCli(IProcessRunner runner, string? gh, string? pathVariable = null) : IGitHubCli
{
    public const string DeviceUrl = "https://github.com/login/device";

    private const string Host = "github.com";

    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(15);

    private static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string>
    {
        ["GH_PROMPT_DISABLED"] = "1",
        ["GH_NO_UPDATE_NOTIFIER"] = "1",
        ["NO_COLOR"] = "1",
    };

    public bool IsAvailable => gh is not null;

    public async Task<string?> AccountAsync(CancellationToken cancellation = default)
    {
        var result = await RunAsync(["auth", "status", "--hostname", Host], ShortTimeout, null, cancellation).ConfigureAwait(false);
        if (!result.Succeeded)
            return null;
        var match = AccountPattern().Match(result.Output);
        return match.Success ? match.Groups[1].Value : null;
    }

    public async Task<string> LoginAsync(Action<string> onCode, CancellationToken cancellation = default)
    {
        var sent = false;
        void OnLine(string line)
        {
            var match = CodePattern().Match(line);
            if (sent || !match.Success)
                return;
            sent = true;
            onCode(match.Groups[1].Value);
        }

        var result = await RunAsync(["auth", "login", "--hostname", Host, "--git-protocol", "https", "--web"], LoginTimeout, OnLine, cancellation)
            .ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        Check(result);
        return await AccountAsync(cancellation).ConfigureAwait(false)
            ?? throw new GitHubCliException(result.Output.Trim());
    }

    public async Task LogoutAsync(string account, CancellationToken cancellation = default) =>
        Check(await RunAsync(["auth", "logout", "--hostname", Host, "--user", account], ShortTimeout, null, cancellation).ConfigureAwait(false));

    public async Task<IReadOnlyList<string>> PrivateRepositoriesAsync(CancellationToken cancellation = default)
    {
        var result = await RunAsync(
            ["repo", "list", "--visibility", "private", "--limit", "200", "--json", "nameWithOwner", "--jq", ".[].nameWithOwner"],
            ShortTimeout, null, cancellation).ConfigureAwait(false);
        Check(result);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => r.Contains('/'))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<string> CreatePrivateRepositoryAsync(string name, CancellationToken cancellation = default)
    {
        var result = await RunAsync(["repo", "create", name, "--private", "--description", "Claude Code settings (HAICtor)"], ShortTimeout, null,
            cancellation).ConfigureAwait(false);
        Check(result);
        var match = RepositoryUrlPattern().Match(result.Output);
        return match.Success ? match.Groups[1].Value : throw new GitHubCliException(result.Output.Trim());
    }

    public async Task<bool> CanPushAsync(string repository, CancellationToken cancellation = default)
    {
        if (gh is null)
            return false;
        var result = await RunAsync(["api", "repos/" + repository, "--jq", ".permissions.push"], ShortTimeout, null, cancellation).ConfigureAwait(false);
        return result.Succeeded && result.Output.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private Task<ProcessResult> RunAsync(IEnumerable<string> arguments, TimeSpan timeout, Action<string>? onLine, CancellationToken cancellation)
    {
        if (gh is null)
            throw new GitHubCliException("GitHub CLI is not installed.");
        var request = new ProcessRequest(gh, CommandLine.Join(arguments), timeout, pathVariable, IncludeErrors: true, Variables);
        return runner.RunAsync(request, onLine, cancellation);
    }

    private static void Check(ProcessResult result)
    {
        if (!result.Succeeded)
            throw new GitHubCliException(result.FailureMessage("gh"));
    }

    // "Logged in to github.com account octocat (keyring)", ou l'ancienne forme "Logged in to github.com as octocat".
    [GeneratedRegex(@"(?:account|\bas)\s+([A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)\b")]
    private static partial Regex AccountPattern();

    // "First copy your one-time code: ABCD-1234"
    [GeneratedRegex(@"\b([A-Z0-9]{4}-[A-Z0-9]{4})\b")]
    private static partial Regex CodePattern();

    // "https://github.com/octocat/claude-config"
    [GeneratedRegex(@"github\.com/([A-Za-z0-9-]+/[A-Za-z0-9._-]+?)(?:\.git)?\s*$", RegexOptions.Multiline)]
    private static partial Regex RepositoryUrlPattern();
}
