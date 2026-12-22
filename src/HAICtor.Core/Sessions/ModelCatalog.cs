using HAICtor.Core.Model;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Stats;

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

    private static readonly string[] ClaudeFamilies = ["fable", "opus", "sonnet", "haiku"];

    private static IReadOnlyList<AcpChoice> _mistral = [];

    /// <summary>Identifiant complet de chaque alias de Claude Code ("claude-opus-5-6" pour "opus").</summary>
    private static IReadOnlyDictionary<string, string> _claudeIds = ClaudeIds([]);

    private static string _default = "";

    /// <summary>Liste des modèles Mistral, version d'un modèle Claude, prix ou modèle par défaut changé (fil quelconque).</summary>
    public static event EventHandler? Changed;

    /// <summary>Tous les modèles : Claude puis Mistral, chaque modèle avec son groupe.</summary>
    public static IReadOnlyList<SessionChoice<string>> Models =>
    [
        .. SessionCommands.Models.Select(choice => choice with { Group = ClaudeGroup }),
        .. _mistral.Select(model => new SessionChoice<string>(model.Value, model.Name, MistralGroup)),
    ];

    /// <summary>
    /// Liste de la barre d'une session : chaque modèle avec son prix, celui des nouvelles sessions marqué. "Modèle par
    /// défaut" (choix laissé à Claude Code) n'y est que s'il est celui de la session ou des nouvelles sessions.
    /// </summary>
    public static IReadOnlyList<SessionChoice<string>> ChoicesFor(string current) =>
    [
        .. Models.Where(choice => choice.Value.Length > 0 || current.Length == 0 || _default.Length == 0)
            .Select(choice => choice with
            {
                IsDefault = choice.Value.Length > 0 && choice.Value == _default,
                Price = ModelPricing.Find(_claudeIds.GetValueOrDefault(choice.Value, choice.Value)) is { } price ? TokenFormat.Price(price) : null,
            }),
    ];

    /// <summary>Modèle des nouvelles sessions (réglage général), vide : celui de Claude Code.</summary>
    public static void SetDefault(string model)
    {
        if (_default == model)
            return;
        _default = model;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Tarifs relus : les prix de la liste sont à refaire.</summary>
    public static void OnPricesChanged() => Changed?.Invoke(null, EventArgs.Empty);

    /// <summary>Nom d'un alias de Claude Code avec sa version : "Opus 5.6" pour "opus".</summary>
    public static string ClaudeName(string alias) => ModelPricing.DisplayName(_claudeIds[alias]);

    /// <summary>
    /// Modèles qui ont répondu sur ce poste : la version la plus haute de chaque famille est celle que Claude Code donne à
    /// l'alias. Famille jamais utilisée : version la plus haute dont le tarif est connu.
    /// </summary>
    public static void SetClaudeUsed(IReadOnlyList<string> models)
    {
        var ids = ClaudeIds(models);
        if (ClaudeFamilies.All(family => ids[family] == _claudeIds[family]))
            return;
        _claudeIds = ids;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static Dictionary<string, string> ClaudeIds(IReadOnlyList<string> models) =>
        ClaudeFamilies.ToDictionary(family => family, family => ModelPricing.LatestClaude(family, models) ?? family);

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

    /// <summary>Plus petit modèle Mistral du catalogue, pour les résumés et les suggestions : un modèle "flash", "small" ou "mini", sinon le premier.</summary>
    public static string? SmallestMistral() =>
        (_mistral.FirstOrDefault(model => IsSmall(model.Value)) ?? _mistral.FirstOrDefault())?.Value;

    /// <summary>Niveaux de réflexion proposés pour un modèle : ceux de Claude Code, ou ceux que Vibe annonce pour lui.</summary>
    public static IReadOnlyList<SessionChoice<string>> EffortsFor(string? model)
    {
        // Une seule lecture de la liste : SetMistral peut la remplacer depuis un autre fil.
        if (string.IsNullOrEmpty(model) || _mistral.FirstOrDefault(choice => choice.Value == model) is not { } mistral)
            return SessionCommands.Efforts;
        return (mistral.ThinkingLevels ?? []).Select(level => new SessionChoice<string>(level, EffortLabel(level))).ToArray();
    }

    /// <summary>Libellé d'un niveau de Vibe : celui du même niveau de Claude Code, "Off", sinon le niveau lui-même.</summary>
    private static string EffortLabel(string level) => level == "off" ? "Off"
        : SessionCommands.Efforts.FirstOrDefault(choice => level.Length > 0 && choice.Value == level)?.Label ?? level;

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
