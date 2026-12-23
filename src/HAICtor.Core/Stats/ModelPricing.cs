using System.Text.RegularExpressions;

namespace HAICtor.Core.Stats;

/// <summary>Tarif de l'API d'un modèle, en dollars par million de tokens.</summary>
/// <param name="CacheRead">Lecture du cache. Écriture : 1,25 fois l'entrée (5 min) ou 2 fois (1 h).</param>
public sealed record ModelPrice(string DisplayName, double Input, double Output, double CacheRead)
{
    public const double CacheWrite5mFactor = 1.25;
    public const double CacheWrite1hFactor = 2;
    public const double FastFactor = 2;

    /// <summary>Coût en dollars de ces tokens.</summary>
    public double Cost(TokenCounts tokens, bool fast = false) =>
        (tokens.Input * Input
         + tokens.CacheRead * CacheRead
         + tokens.CacheWrite5m * Input * CacheWrite5mFactor
         + tokens.CacheWrite1h * Input * CacheWrite1hFactor
         + tokens.Output * Output) / 1_000_000 * (fast ? FastFactor : 1);
}

/// <summary>
/// Tarifs de l'API par modèle : ceux lus en ligne chaque jour (<see cref="ModelPriceUpdater"/>), sinon ceux inscrits dans
/// HAICtor (hors ligne, modèle absent de la liste). Suffixe de date et "[1m]" d'un identifiant ignorés. Modèle inconnu des
/// deux : pas de tarif, tokens comptés quand même.
/// </summary>
public static partial class ModelPricing
{
    private static readonly (string Id, ModelPrice Price)[] Prices =
    [
        ("claude-fable-5-2", new("Fable 5.2", 8, 40, 0.20)),
        ("claude-mythos-5-2", new("Mythos 5.2", 8, 40, 0.20)),
        ("claude-fable-5-1", new("Fable 5.1", 10, 50, 0.25)),
        ("claude-fable-5", new("Fable 5", 10, 50, 1)),
        ("claude-opus-5-6", new("Opus 5.6", 4, 20, 0.20)),
        ("claude-opus-5-5", new("Opus 5.5", 4, 20, 0.20)),
        ("claude-opus-5", new("Opus 5", 5, 25, 0.50)),
        ("claude-opus-4-8", new("Opus 4.8", 5, 25, 0.50)),
        ("claude-opus-4-7", new("Opus 4.7", 5, 25, 0.50)),
        ("claude-opus-4-6", new("Opus 4.6", 5, 25, 0.50)),
        ("claude-sonnet-5-6", new("Sonnet 5.6", 2, 10, 0.10)),
        ("claude-sonnet-5-5", new("Sonnet 5.5", 2, 10, 0.10)),
        ("claude-sonnet-5", new("Sonnet 5", 2, 10, 0.20)),
        ("claude-sonnet-4-6", new("Sonnet 4.6", 3, 15, 0.30)),
        ("claude-haiku-5-5", new("Haiku 5.5", 0.10, 0.50, 0.01)),
        ("claude-haiku-4-5", new("Haiku 4.5", 1, 5, 0.10)),
        // Modèles de Mistral Vibe : identifiants et alias du catalogue de Vibe, tarifs de docs.mistral.ai/inference/pricing.
        .. Same(new("Mistral Large 4", 0.70, 2.10, 0.07), "mistral-large-4-0", "mistral-large-4"),
        .. Same(new("Mistral 5 Flash", 0.21, 0.60, 0.025), "mistral-5-0-flash", "mistral-5-flash", "mistral-flash-5-0"),
        .. Same(new("Mistral 5 Nano", 0.105, 0.30, 0.0125), "mistral-5-0-nano", "mistral-5-nano", "mistral-nano-5-0"),
        .. Same(new("Mistral Medium 3.5", 1.50, 7.50, 0.15),
            "mistral-medium-latest", "mistral-medium-3-5", "mistral-medium-3.5", "mistral-medium", "mistral-vibe-cli-latest"),
        .. Same(new("GLM 5.3", 1.40, 4.40, 0.14), "zai-glm-5-3", "glm-5-3", "zai-glm-5", "zai-glm-latest"),
        .. Same(new("GLM 5.3 Flash", 0.15, 0.50, 0.03), "zai-glm-5-3-flash", "zai-glm-5-3-flash-vibe-free"),
        .. Same(new("DeepSeek V4.1 Flash", 0.30, 1.20, 0.007), "deepseek-v4-1-flash-1017", "deepseek-v4-1-flash"),
    ];

    private static volatile IReadOnlyDictionary<string, ModelPrice>? _online;

    /// <summary>Applique les tarifs lus en ligne, prioritaires sur ceux de HAICtor ; null : tarifs de HAICtor seuls.</summary>
    public static void UseOnline(IReadOnlyDictionary<string, ModelPrice>? prices) =>
        _online = prices is null ? null : new Dictionary<string, ModelPrice>(prices, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<(string, ModelPrice)> Same(ModelPrice price, params string[] ids) => ids.Select(id => (id, price));

    /// <summary>Tarif du modèle, null s'il est inconnu.</summary>
    public static ModelPrice? Find(string? model) =>
        string.IsNullOrEmpty(model) ? null : _online?.GetValueOrDefault(BaseId(model)) ?? BuiltIn(model);

    /// <summary>Tarif inscrit dans HAICtor, null si le modèle n'y est pas.</summary>
    private static ModelPrice? BuiltIn(string model) =>
        Prices.FirstOrDefault(p => string.Equals(p.Id, BaseId(model), StringComparison.OrdinalIgnoreCase)).Price;

    /// <summary>
    /// Nom court du modèle ("Opus 5.5"), dérivé de l'identifiant s'il n'est pas inscrit dans HAICtor ("claude-opus-6-1"
    /// donne "Opus 6.1", "mistral-9-flash" donne "Mistral 9 Flash") : les variantes d'un même modèle (suffixe de date, "[1m]", alias) partagent le même nom.
    /// </summary>
    public static string DisplayName(string model) => BuiltIn(model)?.DisplayName ?? DerivedName(BaseId(model));

    /// <summary>
    /// Identifiant de la version la plus haute d'une famille de Claude ("opus" donne "claude-opus-5-6") parmi <paramref name="models"/>,
    /// ou parmi les modèles dont le tarif est connu s'il n'y en a aucune ; null si la famille est inconnue.
    /// </summary>
    public static string? LatestClaude(string family, IEnumerable<string> models)
    {
        return Latest(models) ?? Latest(Prices.Select(p => p.Id).Concat(_online?.Keys ?? []));

        string? Latest(IEnumerable<string> ids) => ids.Select(BaseId)
            .Select(id => (Id: id, Match: ClaudeId().Match(id)))
            .Where(model => model.Match.Success && string.Equals(model.Match.Groups["family"].Value, family, StringComparison.OrdinalIgnoreCase))
            .Select(model => (model.Id, Version: model.Match.Groups["version"].Value.Split('-').Select(int.Parse).ToArray()))
            .OrderByDescending(model => model.Version[0]).ThenByDescending(model => model.Version.ElementAtOrDefault(1))
            .Select(model => model.Id)
            .FirstOrDefault();
    }

    /// <summary>Famille d'un modèle de Claude ("opus" pour "claude-opus-5-6"), null pour un autre identifiant.</summary>
    public static string? ClaudeFamily(string model) =>
        ClaudeId().Match(BaseId(model)) is { Success: true } claude ? claude.Groups["family"].Value.ToLowerInvariant() : null;

    /// <summary>Nom dérivé d'un identifiant : famille et version d'un modèle de Claude, sinon mots capitalisés.</summary>
    private static string DerivedName(string id) =>
        ClaudeId().Match(id) is { Success: true } claude
            ? $"{Capitalized(claude.Groups["family"].Value)} {claude.Groups["version"].Value.Replace('-', '.')}"
            : string.Join(' ', id.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(Capitalized));

    private static string Capitalized(string word) => word == "gpt" ? "GPT" : char.ToUpperInvariant(word[0]) + word[1..];

    [GeneratedRegex(@"^claude-(?<family>[a-z]+)-(?<version>\d{1,3}(-\d{1,3})?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClaudeId();

    /// <summary>Coût en dollars, null si le modèle est inconnu.</summary>
    public static double? Cost(string model, TokenCounts tokens, bool fast = false) => Find(model)?.Cost(tokens, fast);

    /// <summary>Identifiant sans "[1m]" ni suffixe de date "-AAAAMMJJ" (claude-haiku-4-5-20251001).</summary>
    private static string BaseId(string model)
    {
        var bracket = model.IndexOf('[');
        var id = bracket >= 0 ? model[..bracket] : model;
        return id.Length > 9 && id[^9] == '-' && id[^8..].All(char.IsDigit) ? id[..^9] : id;
    }
}
