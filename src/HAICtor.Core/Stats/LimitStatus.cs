using HAICtor.Core.Activity;

namespace HAICtor.Core.Stats;

/// <summary>
/// Limite d'une jauge estimée par mesure : dollars par point de %, exprimés en tokens équivalents du modèle le plus
/// employé sur la période, % actuel, début de la fenêtre et, pour la jauge 5 h, heure prévue d'atteinte de 100 %.
/// </summary>
public sealed record LimitStatus(GaugeKind Kind, double DollarsPerPercent, ModelPrice Model, double Percent,
    DateTimeOffset? WindowStart, DateTimeOffset? ReachedAt)
{
    public double Tokens => Model.TokensFor(DollarsPerPercent * 100);

    public double RemainingTokens => Model.TokensFor(DollarsPerPercent * Math.Max(0, 100 - Percent));

    /// <summary>Part de la jauge que représente un coût en dollars, en %.</summary>
    public double PercentOf(double dollars) => dollars / DollarsPerPercent;

    public static TimeSpan Window(GaugeKind kind) => kind == GaugeKind.FiveHour ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);

    /// <summary>Durée sur laquelle se calcule la prévision 5 h.</summary>
    public static readonly TimeSpan ForecastSpan = TimeSpan.FromMinutes(30);

    /// <summary>Estimation à partir des relevés gardés et des réponses de la base, null tant que les relevés ne suffisent pas.</summary>
    public static LimitStatus? Compute(StatsDatabase database, GaugeKind kind, UsageGauge? gauge, DateTimeOffset now)
    {
        if (gauge is null)
            return null;
        var from = now - LimitEstimator.History(kind);
        var readings = database.Gauges(kind, from, now);
        if (LimitEstimator.DollarsPerPercent(kind, readings, database.Costs) is not { } perPercent)
            return null;
        var model = database.Totals(UsageGrouping.None, from, now)
            .GroupBy(row => ModelPricing.Find(row.Model))
            .Where(group => group.Key is not null)
            .OrderByDescending(group => group.Sum(row => row.Cost ?? 0))
            .Select(group => group.Key!)
            .FirstOrDefault();
        if (model is null)
            return null;
        return new LimitStatus(kind, perPercent, model, gauge.Percent, gauge.ResetsAt - Window(kind),
            kind == GaugeKind.FiveHour ? LimitEstimator.Forecast(readings, now, ForecastSpan) : null);
    }
}

/// <summary>
/// Limites estimées des deux jauges, recalculées en tâche de fond à la demande (relevé des jauges, fin d'indexation).
/// <see cref="Changed"/> est levé dans le contexte de l'appelant de <see cref="RefreshAsync"/>.
/// </summary>
public sealed class UsageEstimates(StatsDatabase database, UsageTracker tracker, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private bool _running;
    private bool _again;

    public LimitStatus? FiveHour { get; private set; }

    public LimitStatus? SevenDay { get; private set; }

    public event EventHandler? Changed;

    /// <summary>Recalcule les deux limites ; une demande pendant un calcul en relance un seul après lui.</summary>
    public async Task RefreshAsync()
    {
        if (_running)
        {
            _again = true;
            return;
        }
        _running = true;
        try
        {
            do
            {
                _again = false;
                var now = _clock();
                var current = tracker.Current(now);
                (FiveHour, SevenDay) = await Task.Run(() => Compute(current, now));
                Changed?.Invoke(this, EventArgs.Empty);
            }
            while (_again);
        }
        finally
        {
            _running = false;
        }
    }

    private (LimitStatus?, LimitStatus?) Compute(UsageSnapshot? current, DateTimeOffset now)
    {
        try
        {
            return (LimitStatus.Compute(database, GaugeKind.FiveHour, current?.FiveHour, now),
                LimitStatus.Compute(database, GaugeKind.SevenDay, current?.SevenDay, now));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return (FiveHour, SevenDay);
        }
    }
}
