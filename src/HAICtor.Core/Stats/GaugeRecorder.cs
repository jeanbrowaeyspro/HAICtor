using HAICtor.Core.Activity;

namespace HAICtor.Core.Stats;

/// <summary>
/// Garde dans la base chaque relevé des jauges lu sur le service d'utilisation du compte (toutes les 60 s), pour la
/// courbe, l'estimation des limites en tokens et la prévision 5 h. Les valeurs de la barre d'état, de secours, ne sont
/// pas gardées. Les relevés anciens sont ramenés à un par heure au démarrage.
/// </summary>
public sealed class GaugeRecorder : IDisposable
{
    private readonly StatsDatabase _database;
    private readonly UsageTracker _tracker;
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    public GaugeRecorder(StatsDatabase database, UsageTracker tracker, DateTimeOffset now)
    {
        _database = database;
        _tracker = tracker;
        Run(() => _database.CompactGauges(now));
        tracker.Changed += OnTrackerChanged;
    }

    public void Dispose() => _tracker.Changed -= OnTrackerChanged;

    private void OnTrackerChanged(object? sender, EventArgs e) => Record();

    private void Record()
    {
        if (_tracker.Current(DateTimeOffset.Now) is not { Source: UsageSource.Account } snapshot || snapshot.At <= _last)
            return;
        _last = snapshot.At;
        Run(() =>
        {
            if (snapshot.FiveHour is { } fiveHour)
                _database.AddGauge(GaugeKind.FiveHour, new GaugeReading(snapshot.At, fiveHour.Percent, fiveHour.ResetsAt));
            if (snapshot.SevenDay is { } sevenDay)
                _database.AddGauge(GaugeKind.SevenDay, new GaugeReading(snapshot.At, sevenDay.Percent, sevenDay.ResetsAt));
        });
    }

    /// <summary>Base momentanément illisible (verrou, disque) : relevé perdu, jamais d'erreur.</summary>
    private static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
        }
    }
}
