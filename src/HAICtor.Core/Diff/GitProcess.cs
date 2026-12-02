using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sync;

namespace HAICtor.Core.Diff;

/// <summary>
/// git lancé sans fenêtre dans un dossier, sans prendre de verrou (--no-optional-locks) : la lecture n'écrit rien dans
/// le dépôt et ne gêne pas Claude Code. Chemins donnés tels quels (core.quotepath=false).
/// </summary>
public sealed class GitProcess(IProcessRunner runner, ExecutableLocator locator)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private string? _git;

    /// <summary>git trouvé dans le PATH (cherché tant qu'il ne l'a pas été).</summary>
    public bool Exists => (_git ??= locator.Find("git")) is not null;

    /// <summary>Lance git dans <paramref name="folder"/> ; <see cref="Exists"/> doit être vrai.</summary>
    public Task<ProcessResult> RunAsync(string folder, IEnumerable<string> arguments, CancellationToken cancellation = default)
    {
        var request = locator.Request(_git!, CommandLine.Join(["--no-optional-locks", "-c", "core.quotepath=false", "-C", folder, .. arguments]), Timeout)
            with { IncludeErrors = false };
        return runner.RunAsync(request, cancellation: cancellation);
    }
}
