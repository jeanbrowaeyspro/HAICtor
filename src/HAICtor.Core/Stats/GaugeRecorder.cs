using HAICtor.Core.Activity;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Codex;

namespace HAICtor.Core.Stats;

/// <summary>
/// Historique des jauges des comptes Claude et ChatGPT. Seuls les relevés du service Claude servent aux
/// estimations. Les relevés anciens sont ramenés à un par heure au démarrage.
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

    public event EventHandler? Recorded;

    /// <summary>Relevé complet ou partiel de Codex, sans le plafond de dépense.</summary>
    public void RecordCodex(CodexPlanUsage usage, DateTimeOffset at)
    {
        GaugeReading? Reading(CodexGauge? gauge) => gauge is null ? null : new(at, gauge.UsedPercent, gauge.ResetsAt);
        Save(SessionProvider.Codex, Reading(usage.FiveHours), Reading(usage.Week));
    }

    private void OnTrackerChanged(object? sender, EventArgs e)
    {
        if (_tracker.Current(DateTimeOffset.Now) is not { Source: UsageSource.Account } snapshot || snapshot.At <= _last)
            return;
        _last = snapshot.At;
        GaugeReading? Reading(UsageGauge? gauge) => gauge is null ? null : new(snapshot.At, gauge.Percent, gauge.ResetsAt);
        Save(SessionProvider.Claude, Reading(snapshot.FiveHour), Reading(snapshot.SevenDay));
    }

    private void Save(SessionProvider provider, GaugeReading? fiveHour, GaugeReading? week)
    {
        if (fiveHour is null && week is null)
            return;
        if (Run(() =>
        {
            if (fiveHour is not null)
                _database.AddGauge(GaugeKind.FiveHour, fiveHour, provider);
            if (week is not null)
                _database.AddGauge(GaugeKind.SevenDay, week, provider);
        }))
            Recorded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Base momentanément illisible (verrou, disque) : relevé perdu, jamais d'erreur.</summary>
    private static bool Run(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return false;
        }
    }
}
