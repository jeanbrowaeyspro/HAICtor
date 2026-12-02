using HAICtor.Core.Relay;
using HAICtor.Core.Usage;

namespace HAICtor.Core.Activity;

/// <summary>Jauge d'une limite d'utilisation : % consommé, et heure de remise à zéro si elle est encore à venir.</summary>
public sealed record UsageGauge(double Percent, DateTimeOffset? ResetsAt);

/// <summary>Provenance des limites affichées.</summary>
public enum UsageSource
{
    /// <summary>Service d'utilisation du compte, comme l'application Claude.</summary>
    Account,

    /// <summary>Barre d'état de Claude Code (status.json de HAICtor.Relay), en secours.</summary>
    StatusLine,
}

/// <summary>Limites retenues : fenêtres de 5 h et de la semaine (null si inconnues), heure de lecture et provenance.</summary>
public sealed record UsageSnapshot(UsageGauge? FiveHour, UsageGauge? SevenDay, DateTimeOffset At, UsageSource Source);

/// <summary>
/// Limites d'utilisation du compte (fenêtres de 5 h et de la semaine). Source principale : le service d'utilisation
/// du compte (<see cref="UpdateAccount"/>). La barre d'état de Claude Code (<see cref="Update(StatusReading)"/>, la
/// plus récente toutes sessions confondues) ne sert qu'en secours : tant qu'aucune lecture du compte n'a réussi, ou
/// si la dernière date de plus de <see cref="AccountFreshness"/> et que la barre d'état est plus récente.
/// Quelle que soit la source, une fenêtre dont l'heure de remise à zéro est passée est rendue à 0 %.
/// </summary>
public sealed class UsageTracker
{
    /// <summary>Durée pendant laquelle une lecture du compte l'emporte sur la barre d'état.</summary>
    public static readonly TimeSpan AccountFreshness = TimeSpan.FromMinutes(10);

    private DatedWindow? _fiveHour;
    private DatedWindow? _sevenDay;
    private UsageSnapshot? _account;

    /// <summary>Une fenêtre ou l'heure de lecture a changé (fil de l'appelant).</summary>
    public event EventHandler? Changed;

    /// <summary>Prend en compte une barre d'état lue, si elle est plus récente que celle de chaque fenêtre.</summary>
    public void Update(StatusReading reading)
    {
        var changed = Keep(ref _fiveHour, reading.Data.FiveHour, reading.At);
        changed |= Keep(ref _sevenDay, reading.Data.SevenDay, reading.At);
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Prend en compte une lecture du service d'utilisation du compte faite à <paramref name="at"/>.</summary>
    public void UpdateAccount(AccountUsage usage, DateTimeOffset at)
    {
        if (_account?.At > at)
            return;
        _account = new UsageSnapshot(usage.FiveHour, usage.SevenDay, at, UsageSource.Account);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Limites retenues à l'heure <paramref name="now"/>, null tant qu'aucune source ne les a données.</summary>
    public UsageSnapshot? Current(DateTimeOffset now)
    {
        var statusLine = StatusLine();
        var chosen = _account is { } account
                     && (statusLine is null || now - account.At <= AccountFreshness || account.At >= statusLine.At)
            ? account
            : statusLine;
        return chosen is null ? null : chosen with { FiveHour = Expire(chosen.FiveHour, now), SevenDay = Expire(chosen.SevenDay, now) };
    }

    /// <summary>Fenêtre de 5 h, null tant qu'aucune source ne l'a donnée.</summary>
    public UsageGauge? FiveHour(DateTimeOffset now) => Current(now)?.FiveHour;

    /// <summary>Fenêtre de la semaine, null tant qu'aucune source ne l'a donnée.</summary>
    public UsageGauge? SevenDay(DateTimeOffset now) => Current(now)?.SevenDay;

    private UsageSnapshot? StatusLine()
    {
        if (_fiveHour is null && _sevenDay is null)
            return null;
        var at = _fiveHour is null ? _sevenDay!.At
            : _sevenDay is null ? _fiveHour.At
            : _fiveHour.At > _sevenDay.At ? _fiveHour.At : _sevenDay.At;
        return new UsageSnapshot(Gauge(_fiveHour), Gauge(_sevenDay), at, UsageSource.StatusLine);
    }

    private static bool Keep(ref DatedWindow? slot, UsageWindow? window, DateTimeOffset at)
    {
        if (window is null || slot?.At > at)
            return false;
        var changed = slot?.Window != window;
        slot = new DatedWindow(window, at);
        return changed;
    }

    private static UsageGauge? Gauge(DatedWindow? slot) =>
        slot is null ? null : new UsageGauge(slot.Window.UsedPercent, slot.Window.ResetsAt);

    private static UsageGauge? Expire(UsageGauge? gauge, DateTimeOffset now) =>
        gauge?.ResetsAt <= now ? new UsageGauge(0, null) : gauge;

    private sealed record DatedWindow(UsageWindow Window, DateTimeOffset At);
}
