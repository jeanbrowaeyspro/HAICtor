using HAICtor.Core.Extensions;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.ClaudeCode;

/// <summary>Contrôle de santé en échec : la famille de fonctions touchée et la raison.</summary>
public sealed record HealthIssue(FunctionFamily Family, string Text);

/// <summary>
/// Contrôle de santé au démarrage de ce que HAICtor lit chez Claude Code : sorties des commandes "plugin list" et
/// "mcp list" (lues par les mêmes analyseurs que les Paramètres, qui signalent leurs écarts à <see cref="FormatDrift"/>),
/// dossier des sessions (.jsonl), relais des hooks et de la barre d'état. Claude Code absent ou muet est constaté par
/// <see cref="ClaudeCodeVersion"/>, pas ici.
/// </summary>
/// <param name="claude">Claude Code, lancé sans fenêtre (faux dans les tests).</param>
/// <param name="projectsRoot">Dossier projects de Claude Code, où sont écrits les .jsonl.</param>
/// <param name="relayExecutable">Relais appelé par les hooks et la barre d'état.</param>
public sealed class ClaudeCodeHealthCheck(IClaudeExtensions claude, string projectsRoot, string relayExecutable)
{
    public async Task<IReadOnlyList<HealthIssue>> RunAsync(CancellationToken cancellation = default)
    {
        var issues = new List<HealthIssue>();
        if (!Directory.Exists(projectsRoot))
            issues.Add(new(FunctionFamily.History, "dossier des sessions introuvable"));
        if (!File.Exists(relayExecutable))
        {
            issues.Add(new(FunctionFamily.StatusLine, "relais de HAICtor introuvable"));
            issues.Add(new(FunctionFamily.Activity, "relais de HAICtor introuvable"));
        }
        if (!claude.IsAvailable)
            return issues;

        var plugins = await claude.RunAsync(ClaudeExtensions.ListPlugins, cancellation).ConfigureAwait(false);
        if (plugins.Succeeded)
            ClaudeExtensions.ParsePlugins(plugins.Output);
        else
            issues.Add(new(FunctionFamily.Extensions, "commande \"claude plugin list\" en échec"));

        var connectors = await claude.RunAsync(ClaudeExtensions.ListConnectors, cancellation).ConfigureAwait(false);
        if (connectors.Succeeded)
            ClaudeExtensions.ParseConnectors(connectors.Output);
        else
            issues.Add(new(FunctionFamily.Extensions, "commande \"claude mcp list\" en échec"));
        return issues;
    }

    /// <summary>Dossier des sessions de Claude Code, tel que l'environnement le donne.</summary>
    public static string DefaultProjectsRoot() => TranscriptLocator.ProjectsRoot();
}
