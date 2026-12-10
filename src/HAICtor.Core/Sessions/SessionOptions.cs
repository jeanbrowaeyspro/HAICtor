namespace HAICtor.Core.Sessions;

/// <summary>
/// Mode de permission, modèle et effort d'une session : passés au lancement de Claude Code, mémorisés par session
/// et par environnement (dernier choix), avec un réglage général pour les nouvelles sessions. Modèle ou effort
/// vide : valeur par défaut de Claude Code.
/// </summary>
public sealed record SessionOptions
{
    public PermissionMode PermissionMode { get; init; } = PermissionMode.Manual;

    public string Model { get; init; } = "";

    public string Effort { get; init; } = "";
}

/// <summary>Entrée d'un sélecteur : valeur transmise à Claude Code et libellé (clé de traduction).</summary>
public sealed record SessionChoice<T>(T Value, string Label);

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

    /// <summary>Alias de modèle reconnus par Claude Code (--model, /model).</summary>
    public static IReadOnlyList<SessionChoice<string>> Models { get; } =
    [
        new("", "Default model"),
        new("fable", "Fable"),
        new("opus", "Opus"),
        new("opus[1m]", "Opus (1M context)"),
        new("sonnet", "Sonnet"),
        new("haiku", "Haiku"),
    ];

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
    /// Choix lisibles par Claude Code : un modèle ou un effort qu'il ne connaît pas (venu d'un autre agent) est remplacé
    /// par sa valeur par défaut.
    /// </summary>
    public static SessionOptions ForClaude(SessionOptions options) => options with
    {
        Model = Models.Any(choice => choice.Value == options.Model) ? options.Model : "",
        Effort = Efforts.Any(choice => choice.Value == options.Effort) ? options.Effort : "",
    };

    /// <summary>Changement de modèle en cours de session ; vide : retour au modèle par défaut.</summary>
    public static string Model(string model) => $"/model {Or(model, "default")}";

    /// <summary>Changement d'effort en cours de session ; vide : retour au réglage automatique.</summary>
    public static string Effort(string effort) => $"/effort {Or(effort, "auto")}";

    private static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
