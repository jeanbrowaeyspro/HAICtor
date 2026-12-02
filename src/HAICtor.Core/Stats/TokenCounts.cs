namespace HAICtor.Core.Stats;

/// <summary>
/// Tokens d'une réponse ou d'un total : entrée, cache lu, cache écrit (5 min et 1 h), sortie dont réflexion. Le mode
/// rapide est compté à part car il double le tarif.
/// </summary>
public sealed record TokenCounts(long Input, long CacheRead, long CacheWrite5m, long CacheWrite1h, long Output, long Thinking)
{
    public static readonly TokenCounts Zero = new(0, 0, 0, 0, 0, 0);

    public long CacheWrite => CacheWrite5m + CacheWrite1h;

    /// <summary>Entrée totale : entrée non cachée, cache lu et cache écrit.</summary>
    public long TotalInput => Input + CacheRead + CacheWrite;

    /// <summary>Tous les tokens, sans pondération.</summary>
    public long Total => TotalInput + Output;

    /// <summary>Part de l'entrée totale lue dans le cache, de 0 à 1 (0 sans entrée).</summary>
    public double CacheReadRate => TotalInput == 0 ? 0 : (double)CacheRead / TotalInput;

    public static TokenCounts operator +(TokenCounts a, TokenCounts b) =>
        new(a.Input + b.Input, a.CacheRead + b.CacheRead, a.CacheWrite5m + b.CacheWrite5m, a.CacheWrite1h + b.CacheWrite1h,
            a.Output + b.Output, a.Thinking + b.Thinking);

    public static TokenCounts Sum(IEnumerable<TokenCounts> counts) => counts.Aggregate(Zero, (a, b) => a + b);
}

/// <summary>Une réponse de Claude lue dans un fichier .jsonl : un seul enregistrement par identifiant de message.</summary>
/// <param name="AgentId">Sous-agent qui a produit la réponse, null pour la session elle-même.</param>
/// <param name="Effort">Effort demandé pour cette réponse, null s'il n'est pas noté (anciens fichiers, modèle sans effort).</param>
/// <param name="Fast">Mode rapide (tarif doublé).</param>
public sealed record UsageRecord(
    string MessageId, string SessionId, string? AgentId, DateTimeOffset At, string Model, string? Effort, TokenCounts Tokens, bool Fast);
