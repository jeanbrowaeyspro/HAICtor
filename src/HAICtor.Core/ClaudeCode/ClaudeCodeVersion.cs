using HAICtor.Core.Diagnostics;
using HAICtor.Core.Prerequisites;

namespace HAICtor.Core.ClaudeCode;

/// <summary>
/// Version de Claude Code installée, lue au démarrage et comparée à <see cref="ClaudeCodeFormat.ValidatedVersion"/> :
/// une version plus récente peut avoir changé ce que HAICtor lit à l'écran ou dans ses fichiers (écarts dans le journal,
/// <see cref="FormatDrift"/>).
/// </summary>
public sealed class ClaudeCodeVersion
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public static ClaudeCodeVersion Shared { get; } = new();

    /// <summary>Version installée, null tant qu'elle n'est pas lue ou si Claude Code est absent.</summary>
    public string? Installed { get; private set; }

    /// <summary>La lecture de la version est terminée (réussie ou non).</summary>
    public bool IsDetected { get; private set; }

    /// <summary>Claude Code est introuvable ou muet : la lecture est terminée et n'a donné aucune version.</summary>
    public bool IsMissing => IsDetected && Installed is null;

    /// <summary>La version installée est plus récente que celle pour laquelle HAICtor a été validé.</summary>
    public bool IsNewerThanValidated => Installed is { } version && VersionText.Compare(version, ClaudeCodeFormat.ValidatedVersion) > 0;

    /// <summary>Lit la version par "claude --version" ; rien si Claude Code est absent ou ne répond pas.</summary>
    public async Task DetectAsync(ExternalTools tools)
    {
        try
        {
            if (tools.Claude is not { } file)
                return;
            var result = await tools.Runner.RunAsync(tools.Locator.Request(file, "--version", Timeout)).ConfigureAwait(false);
            if (result.Succeeded)
                Set(VersionText.Parse(result.Output));
        }
        catch (Exception exception)
        {
            Log.Warning("Lecture de la version de Claude Code en échec", exception);
        }
        finally
        {
            IsDetected = true;
        }
    }

    /// <summary>Retient la version lue et l'écrit dans le journal, en avertissement si elle est plus récente que la version validée.</summary>
    public void Set(string? version)
    {
        if (version is null || version == Installed)
            return;
        Installed = version;
        if (IsNewerThanValidated)
            Log.Warning($"Claude Code {version} installé, plus récent que la version validée pour HAICtor ({ClaudeCodeFormat.ValidatedVersion}).");
        else
            Log.Info($"Claude Code {version} installé (version validée pour HAICtor : {ClaudeCodeFormat.ValidatedVersion}).");
    }
}
