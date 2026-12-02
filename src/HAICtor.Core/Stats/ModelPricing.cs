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
    ];

    /// <summary>Tarif du modèle, null s'il est inconnu.</summary>
    public static ModelPrice? Find(string? model) =>
        string.IsNullOrEmpty(model) ? null : Prices.FirstOrDefault(p => Matches(model, p.Prefix)).Price;

    /// <summary>Nom court du modèle ("Opus 5.5"), l'identifiant lui-même s'il est inconnu.</summary>
    public static string DisplayName(string model) => Find(model)?.DisplayName ?? model;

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
