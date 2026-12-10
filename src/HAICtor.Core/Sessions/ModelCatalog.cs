using HAICtor.Core.Model;
using HAICtor.Core.Providers.Acp;

namespace HAICtor.Core.Sessions;

/// <summary>
/// Liste unique des modèles de la barre de session : ceux de Claude Code, puis ceux de Mistral Vibe (lus au démarrage
/// de HAICtor, mis à jour à l'ouverture d'une session Mistral). Le fournisseur d'une session se déduit de son modèle.
/// </summary>
public static class ModelCatalog
{
    /// <summary>Groupe des modèles Claude dans la liste.</summary>
    public const string ClaudeGroup = "Claude";

    /// <summary>Groupe des modèles Mistral dans la liste.</summary>
    public const string MistralGroup = "Mistral";

    /// <summary>Niveaux de réflexion du plus faible au plus fort, pour choisir le plus proche chez l'autre fournisseur.</summary>
    private static readonly string[] EffortScale = ["off", "low", "medium", "high", "xhigh", "max"];

    private static readonly Dictionary<string, string> EffortLabels = new()
    {
        ["off"] = "Off",
        ["low"] = "Low",
        ["medium"] = "Medium",
        ["high"] = "High",
        ["xhigh"] = "Extra high",
        ["max"] = "Max",
    };

    private static IReadOnlyList<AcpChoice> _mistral = [];

    /// <summary>Liste des modèles Mistral changée (fil quelconque).</summary>
    public static event EventHandler? Changed;

    /// <summary>Modèles Mistral connus (vide sans Vibe, compte non connecté ou avant la première lecture).</summary>
    public static IReadOnlyList<AcpChoice> MistralModels => _mistral;

    /// <summary>Liste de la barre : Claude puis Mistral, chaque modèle avec son groupe.</summary>
    public static IReadOnlyList<SessionChoice<string>> Models =>
    [
        .. SessionCommands.Models.Select(choice => choice with { Group = ClaudeGroup }),
        .. _mistral.Select(model => new SessionChoice<string>(model.Value, model.Name, MistralGroup)),
    ];

    /// <summary>Modèles fournis par Vibe ; une liste identique ne change rien.</summary>
    public static void SetMistral(IReadOnlyList<AcpChoice> models)
    {
        var previous = _mistral;
        if (previous.Count == models.Count && previous.Zip(models).All(pair => pair.First.Value == pair.Second.Value
                && pair.First.Name == pair.Second.Name
                && (pair.First.ThinkingLevels ?? []).SequenceEqual(pair.Second.ThinkingLevels ?? [])))
            return;
        _mistral = models.ToArray();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Fournisseur d'un modèle : Mistral pour un modèle de Vibe, Claude pour les autres (alias de Claude Code, modèle
    /// par défaut, modèle inconnu).
    /// </summary>
    public static SessionProvider ProviderOf(string? model) =>
        !string.IsNullOrEmpty(model) && _mistral.Any(choice => choice.Value == model) ? SessionProvider.Mistral : SessionProvider.Claude;

    /// <summary>Plus petit modèle Mistral, pour les résumés : un modèle "flash", "small" ou "mini" s'il y en a, sinon le premier.</summary>
    public static string? SmallestMistral() =>
        (_mistral.FirstOrDefault(model => IsSmall(model.Value)) ?? _mistral.FirstOrDefault())?.Value;

    /// <summary>Niveaux de réflexion proposés pour un modèle : ceux de Claude Code, ou ceux que Vibe annonce pour lui.</summary>
    public static IReadOnlyList<SessionChoice<string>> EffortsFor(string? model)
    {
        if (ProviderOf(model) == SessionProvider.Claude)
            return SessionCommands.Efforts;
        var levels = _mistral.First(choice => choice.Value == model).ThinkingLevels ?? [];
        return levels.Select(level => new SessionChoice<string>(level, EffortLabels.GetValueOrDefault(level, level))).ToArray();
    }

    /// <summary>
    /// Effort accepté par le modèle : le même s'il le propose, sinon le niveau proposé le plus proche (à égalité, le
    /// plus faible). Vide (défaut de l'agent) pour un effort vide ou inconnu, ou un modèle sans niveaux.
    /// </summary>
    public static string NearestEffort(string effort, string? model)
    {
        var offered = EffortsFor(model).Select(choice => choice.Value).ToList();
        if (offered.Contains(effort))
            return effort;
        var wanted = Array.IndexOf(EffortScale, effort);
        if (wanted < 0 || offered.Count == 0)
            return "";
        return offered.Where(level => Array.IndexOf(EffortScale, level) >= 0)
            .OrderBy(level => Math.Abs(Array.IndexOf(EffortScale, level) - wanted))
            .ThenBy(level => Array.IndexOf(EffortScale, level))
            .DefaultIfEmpty(offered[0])
            .First();
    }

    private static bool IsSmall(string model) =>
        model.Contains("flash", StringComparison.OrdinalIgnoreCase) || model.Contains("small", StringComparison.OrdinalIgnoreCase)
        || model.Contains("mini", StringComparison.OrdinalIgnoreCase);
}
