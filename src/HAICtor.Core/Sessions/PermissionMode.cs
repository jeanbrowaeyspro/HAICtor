namespace HAICtor.Core.Sessions;

/// <summary>Mode de permission de Claude Code proposé par HAICtor.</summary>
public enum PermissionMode
{
    /// <summary>Chaque modification et commande est soumise à validation (default, ou manual en ligne de commande).</summary>
    Manual,

    /// <summary>Les modifications de fichiers sont acceptées sans demande.</summary>
    AcceptEdits,

    /// <summary>Claude prépare un plan sans rien modifier.</summary>
    Plan,

    /// <summary>Les demandes sont tranchées par le classifieur de Claude Code.</summary>
    Auto,
}

/// <summary>
/// Noms des modes pour Claude Code et ordre dans lequel Maj+Tab les fait tourner
/// (default, acceptEdits, plan, auto, puis retour à default).
/// </summary>
public static class PermissionModes
{
    /// <summary>Ordre du cycle de Maj+Tab dans Claude Code.</summary>
    public static IReadOnlyList<PermissionMode> CycleOrder => Cycle;

    private static readonly PermissionMode[] Cycle =
        [PermissionMode.Manual, PermissionMode.AcceptEdits, PermissionMode.Plan, PermissionMode.Auto];

    /// <summary>Valeur de l'option --permission-mode.</summary>
    public static string CliName(PermissionMode mode) => mode switch
    {
        PermissionMode.AcceptEdits => "acceptEdits",
        PermissionMode.Plan => "plan",
        PermissionMode.Auto => "auto",
        _ => "manual",
    };

    /// <summary>Mode écrit par Claude Code (permissionMode des fichiers .jsonl), null s'il n'est pas proposé par HAICtor.</summary>
    public static PermissionMode? Parse(string? name) => name switch
    {
        "default" or "manual" => PermissionMode.Manual,
        "acceptEdits" => PermissionMode.AcceptEdits,
        "plan" => PermissionMode.Plan,
        "auto" => PermissionMode.Auto,
        _ => null,
    };

    /// <summary>Mode qui suit <paramref name="mode"/> dans le cycle de Maj+Tab.</summary>
    public static PermissionMode Next(PermissionMode mode) => Cycle[(Array.IndexOf(Cycle, mode) + 1) % Cycle.Length];

    /// <summary>Nombre d'appuis sur Maj+Tab pour passer de <paramref name="from"/> à <paramref name="to"/> (le cycle ne va que dans un sens).</summary>
    public static int CycleSteps(PermissionMode from, PermissionMode to)
    {
        var count = Cycle.Length;
        return (Array.IndexOf(Cycle, to) - Array.IndexOf(Cycle, from) + count) % count;
    }
}
