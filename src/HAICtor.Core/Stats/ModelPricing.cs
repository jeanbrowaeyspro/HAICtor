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

    /// <summary>
    /// Tokens équivalents : coût rapporté au prix de l'entrée du modèle. Un token de sortie compte autant que les tokens
    /// d'entrée qui coûtent le même prix.
    /// </summary>
    public double Weighted(TokenCounts tokens, bool fast = false) => Cost(tokens, fast) * 1_000_000 / Input;

    /// <summary>Tokens équivalents de ce modèle pour un montant en dollars.</summary>
    public double TokensFor(double dollars) => dollars * 1_000_000 / Input;
}

/// <summary>
/// Tarifs de l'API par modèle, inscrits dans HAICtor et mis à jour avec ses versions. Un identifiant est rapproché du
/// préfixe connu le plus long (suffixe de date ou "[1m]" ignorés). Modèle inconnu : pas de tarif, tokens comptés quand même.
/// </summary>
public static class ModelPricing
{
    private static readonly (string Prefix, ModelPrice Price)[] Prices =
    [
        ("claude-fable-5-2", new("Fable 5.2", 8, 40, 0.20)),
        ("claude-mythos-5-2", new("Mythos 5.2", 8, 40, 0.80)),
        ("claude-fable-5-1", new("Fable 5.1", 10, 50, 1)),
        ("claude-fable-5", new("Fable 5", 10, 50, 1)),
        ("claude-opus-5-5", new("Opus 5.5", 4, 20, 0.20)),
        ("claude-opus-5", new("Opus 5", 5, 25, 0.50)),
        ("claude-opus-4-8", new("Opus 4.8", 5, 25, 0.50)),
        ("claude-opus-4-7", new("Opus 4.7", 5, 25, 0.50)),
        ("claude-opus-4-6", new("Opus 4.6", 5, 25, 0.50)),
        ("claude-sonnet-5-5", new("Sonnet 5.5", 2, 10, 0.10)),
        ("claude-sonnet-5", new("Sonnet 5", 2, 10, 0.20)),
        ("claude-sonnet-4-6", new("Sonnet 4.6", 3, 15, 0.30)),
        ("claude-haiku-5-5", new("Haiku 5.5", 0.10, 0.50, 0.01)),
        ("claude-haiku-4-5", new("Haiku 4.5", 1, 5, 0.10)),
        // Modèles de Mistral Vibe : identifiants et alias du catalogue de Vibe, tarifs de docs.mistral.ai/inference/pricing.
        .. Same(new("Mistral Large 4", 0.70, 2.10, 0.07), "mistral-large-4-0", "mistral-large-4"),
        .. Same(new("Mistral Medium 3.5", 1.50, 7.50, 0.15),
            "mistral-medium-latest", "mistral-medium-3-5", "mistral-medium-3.5", "mistral-medium", "mistral-vibe-cli-latest"),
        .. Same(new("GLM 5.3", 1.40, 4.40, 0.14), "zai-glm-5-3", "glm-5-3", "zai-glm-5", "zai-glm-latest"),
        .. Same(new("GLM 5.3 Flash", 0.15, 0.50, 0.03), "zai-glm-5-3-flash", "zai-glm-5-3-flash-vibe-free"),
        .. Same(new("DeepSeek V4.1 Flash", 0.30, 1.20, 0.007), "deepseek-v4-1-flash-1017", "deepseek-v4-1-flash"),
    ];

    private static IEnumerable<(string, ModelPrice)> Same(ModelPrice price, params string[] ids) => ids.Select(id => (id, price));

    /// <summary>Tarif du modèle, null s'il est inconnu.</summary>
    public static ModelPrice? Find(string? model) =>
        string.IsNullOrEmpty(model) ? null : Prices.FirstOrDefault(p => Matches(model, p.Prefix)).Price;

    /// <summary>
    /// Nom court du modèle ("Opus 5.5"), dérivé de l'identifiant s'il est inconnu ("mistral-5-flash" donne
    /// "Mistral 5 Flash") : les variantes d'un même modèle (suffixe de date, "[1m]", alias) partagent le même nom.
    /// </summary>
    public static string DisplayName(string model) => Find(model)?.DisplayName ?? DerivedName(model);

    /// <summary>Nom dérivé d'un identifiant inconnu : "[1m]" et suffixe de date ignorés, mots capitalisés.</summary>
    private static string DerivedName(string model)
    {
        var name = model;
        var bracket = name.IndexOf('[');
        if (bracket >= 0)
            name = name[..bracket];
        if (name.Length >= 9 && name[^9] == '-' && name[^8..].All(char.IsDigit))
            name = name[..^9];
        return string.Join(' ', name.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
    }

    /// <summary>Coût en dollars, null si le modèle est inconnu.</summary>
    public static double? Cost(string model, TokenCounts tokens, bool fast = false) => Find(model)?.Cost(tokens, fast);

    /// <summary>Identifiant égal au préfixe, ou suivi seulement d'un "[1m]" ou d'une date.</summary>
    private static bool Matches(string model, string prefix) =>
        model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (model.Length == prefix.Length || model[prefix.Length] == '[' || IsDateSuffix(model, prefix.Length));

    /// <summary>Suffixe "-AAAAMMJJ" juste après le préfixe (claude-haiku-4-5-20251001).</summary>
    private static bool IsDateSuffix(string model, int index) =>
        model.Length >= index + 9 && model[index] == '-' && model.Substring(index + 1, 8).All(char.IsDigit);
}
