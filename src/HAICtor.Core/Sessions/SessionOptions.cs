namespace HAICtor.Core.Sessions;

/// <summary>
/// Mode de permission, modèle et effort d'une session : passés au lancement de Claude Code, mémorisés par session
/// et par environnement (dernier choix), avec un réglage général pour les nouvelles sessions. Modèle ou effort
/// vide : valeur par défaut de Claude Code.
/// </summary>
public sealed record SessionOptions
{
    public PermissionMode PermissionMode { get; init; } = PermissionMode.Manual;

    public string Model { get; init => field = SessionCommands.CurrentModel(value); } = "";

    public string Effort { get; init; } = "";
}

/// <summary>
/// Entrée d'un sélecteur : valeur transmise à l'agent, libellé (clé de traduction) et groupe de la liste (fournisseur),
/// null hors groupe.
/// </summary>
public sealed record SessionChoice<T>(T Value, string Label, string? Group = null)
{
    /// <summary>Choix des nouvelles sessions (réglage général), marqué dans la liste.</summary>
    public bool IsDefault { get; init; }

    /// <summary>Prix affiché au bout de la ligne, null s'il n'est pas connu.</summary>
    public string? Price { get; init; }
}

/// <summary>Choix proposés par la barre de session et commandes tapées dans Claude Code pour les appliquer.</summary>
public static class SessionCommands
{
    /// <summary>Maj+Tab (séquence xterm) : fait passer Claude Code au mode de permission suivant.</summary>
    public const string CyclePermissionModeKey = "\e[Z";

    public const string Compact = "/compact";

    public static IReadOnlyList<SessionChoice<PermissionMode>> PermissionModes { get; } =
    [
        new(PermissionMode.Manual, "Manual"),
        new(PermissionMode.AcceptEdits, "Accept edits"),
        new(PermissionMode.Plan, "Plan"),
        new(PermissionMode.Auto, "Auto"),
    ];

    /// <summary>Alias de modèle reconnus par Claude Code (--model, /model), avec la version connue de chacun ("Opus 5.6").</summary>
    public static IReadOnlyList<SessionChoice<string>> Models =>
    [
        new("", "Default model"),
        new("fable", ModelCatalog.ClaudeName("fable")),
        new("opus", ModelCatalog.ClaudeName("opus")),
        new("sonnet", ModelCatalog.ClaudeName("sonnet")),
        new("haiku", ModelCatalog.ClaudeName("haiku")),
    ];

    /// <summary>
    /// Modèle à utiliser pour un réglage enregistré : "opus[1m]", retiré du menu de Claude Code depuis que la fenêtre de
    /// 1M est celle d'Opus, devient "opus".
    /// </summary>
    public static string CurrentModel(string model) =>
        string.Equals(model, "opus[1m]", StringComparison.OrdinalIgnoreCase) ? "opus" : model;

    /// <summary>Niveaux de --effort et /effort.</summary>
    public static IReadOnlyList<SessionChoice<string>> Efforts { get; } =
    [
        new("", "Default effort"),
        new("low", "Low"),
        new("medium", "Medium"),
        new("high", "High"),
        new("xhigh", "Extra high"),
        new("max", "Max"),
    ];

    /// <summary>
    /// Choix lisibles par Claude Code : un modèle qu'il ne connaît pas (venu d'un autre agent) est remplacé par le modèle
    /// par défaut, un effort qu'il n'a pas par le plus proche.
    /// </summary>
    public static SessionOptions ForClaude(SessionOptions options)
    {
        var model = Models.Any(choice => choice.Value == options.Model) ? options.Model : "";
        return options with { Model = model, Effort = ModelCatalog.NearestEffort(options.Effort, model) };
    }

    /// <summary>Changement de modèle en cours de session ; vide : retour au modèle par défaut.</summary>
    public static string Model(string model) => $"/model {Or(model, "default")}";

    /// <summary>Changement d'effort en cours de session ; vide : retour au réglage automatique.</summary>
    public static string Effort(string effort) => $"/effort {Or(effort, "auto")}";

    private static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
