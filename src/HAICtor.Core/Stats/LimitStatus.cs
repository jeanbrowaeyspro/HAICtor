using HAICtor.Core.Activity;

namespace HAICtor.Core.Stats;

/// <summary>Limite d'une jauge estimée par mesure : dollars par point de % et début de la fenêtre en cours.</summary>
public sealed record LimitStatus(GaugeKind Kind, double DollarsPerPercent, DateTimeOffset? WindowStart)
{
    /// <summary>Part de la jauge que représente un coût en dollars, en %.</summary>
    public double PercentOf(double dollars) => dollars / DollarsPerPercent;

    public static TimeSpan Window(GaugeKind kind) => kind == GaugeKind.FiveHour ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);

    /// <summary>Estimation à partir des relevés gardés et des réponses de la base, null tant que les relevés ne suffisent pas.</summary>
    public static LimitStatus? Compute(StatsDatabase database, GaugeKind kind, UsageGauge? gauge, DateTimeOffset now)
    {
        if (gauge is null)
            return null;
        var readings = database.Gauges(kind, now - LimitEstimator.History(kind), now);
        return LimitEstimator.DollarsPerPercent(kind, readings, database.Costs) is { } perPercent
            ? new LimitStatus(kind, perPercent, gauge.ResetsAt - Window(kind))
            : null;
    }
}

/// <summary>
/// Limites estimées des deux jauges et heure prévue d'atteinte de la limite 5 h, recalculées en tâche de fond à la demande (relevé des jauges, fin d'indexation).
/// <see cref="Changed"/> est levé dans le contexte de l'appelant de <see cref="RefreshAsync"/>.
/// </summary>
public sealed class UsageEstimates(StatsDatabase database, UsageTracker tracker, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private bool _running;
    private bool _again;

    public LimitStatus? FiveHour { get; private set; }

    public LimitStatus? SevenDay { get; private set; }

    /// <summary>
    /// Heure prévue d'atteinte de la limite 5 h au rythme de la dernière demi-heure, null si elle ne serait pas atteinte
    /// avant la remise à zéro. Les relevés seuls suffisent, sans rapport connu entre coût et %.
    /// </summary>
    public DateTimeOffset? FiveHourReachedAt { get; private set; }

    public event EventHandler? Changed;

    /// <summary>Recalcule les limites et la prévision ; une demande pendant un calcul en relance un seul après lui.</summary>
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
                (FiveHour, SevenDay, FiveHourReachedAt) = await Task.Run(() => Compute(current, now));
                Changed?.Invoke(this, EventArgs.Empty);
            }
            while (_again);
        }
        finally
        {
            _running = false;
        }
    }

    private (LimitStatus?, LimitStatus?, DateTimeOffset?) Compute(UsageSnapshot? current, DateTimeOffset now)
    {
        try
        {
            return (LimitStatus.Compute(database, GaugeKind.FiveHour, current?.FiveHour, now),
                LimitStatus.Compute(database, GaugeKind.SevenDay, current?.SevenDay, now),
                LimitEstimator.Forecast(database.Gauges(GaugeKind.FiveHour, now - LimitEstimator.ForecastSpan, now), now, LimitEstimator.ForecastSpan));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return (FiveHour, SevenDay, FiveHourReachedAt);
        }
    }
}
