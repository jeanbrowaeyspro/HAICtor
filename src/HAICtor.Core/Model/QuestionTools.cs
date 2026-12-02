namespace HAICtor.Core.Model;

/// <summary>
/// Outils de Claude Code qui posent une question à l'utilisateur (choix à faire, plan à valider) au lieu de demander
/// une autorisation : la réponse se donne dans le terminal, même quand Claude Code passe par le hook d'autorisation.
/// </summary>
public static class QuestionTools
{
    /// <summary>Questions à choix.</summary>
    public const string Ask = "AskUserQuestion";

    /// <summary>Plan à valider.</summary>
    public const string Plan = "ExitPlanMode";

    private static readonly HashSet<string> Names = [Ask, Plan];

    public static bool Contains(string? tool) => tool is not null && Names.Contains(tool);
}
