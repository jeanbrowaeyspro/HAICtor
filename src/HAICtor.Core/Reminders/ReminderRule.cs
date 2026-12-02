using System.Text.Json.Serialization;
using HAICtor.Core.Localization;

namespace HAICtor.Core.Reminders;

/// <summary>
/// Répétition d'un rappel : donne l'échéance qui suit un instant et se décrit en clair. Les heures sont des heures
/// locales (9 h 00 reste 9 h 00 après un changement d'heure).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OnceRule), "once")]
[JsonDerivedType(typeof(IntervalRule), "interval")]
[JsonDerivedType(typeof(DailyRule), "daily")]
[JsonDerivedType(typeof(WeeklyRule), "weekly")]
[JsonDerivedType(typeof(MonthlyRule), "monthly")]
public abstract record ReminderRule
{
    /// <summary>Première échéance strictement après <paramref name="after"/>, null s'il n'y en a plus.</summary>
    public abstract DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone);

    /// <summary>Répétition en clair : "Tous les jours à 9 h 00".</summary>
    public abstract string Describe();

    /// <summary>Erreur de saisie (texte traduit), null si la règle est correcte.</summary>
    public virtual string? Validate() => null;

    /// <summary>
    /// Instant d'une heure locale. Heure sautée au passage à l'heure d'été : décalée d'autant (2 h 30 devient 3 h 30).
    /// Heure vécue deux fois au retour à l'heure d'hiver : la première.
    /// </summary>
    public static DateTimeOffset ToInstant(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var offset = zone.IsInvalidTime(local) ? zone.GetUtcOffset(local.AddDays(-1))
            : zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

/// <summary>Une seule fois, à une date et une heure données.</summary>
public sealed record OnceRule : ReminderRule
{
    public DateOnly Date { get; init; }

    public TimeOnly Time { get; init; }

    public override DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone)
    {
        var at = ToInstant(Date.ToDateTime(Time), zone);
        return at > after ? at : null;
    }

    public override string Describe() => Localizer.Instance.Format("Once, on {0}", ReminderText.Moment(Date, Time));
}

/// <summary>Règle qui sonne à des heures données de certains jours : chaque jour, certains jours, chaque mois, intervalle.</summary>
public abstract record DayTimesRule : ReminderRule
{
    /// <summary>Recherche limitée à un peu plus d'un an : toute règle correcte sonne au moins une fois par mois.</summary>
    private const int SearchDays = 400;

    /// <summary>Échéances d'un jour, en durée depuis son minuit local, croissantes (au-delà de 24 h : plage qui passe minuit).</summary>
    protected abstract IEnumerable<TimeSpan> TimesOn(DateOnly day);

    public override DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone)
    {
        // La veille d'abord : sa plage horaire peut se poursuivre après minuit.
        var first = DateOnly.FromDateTime(ReminderText.Local(after, zone)).AddDays(-1);
        for (var day = first; day <= first.AddDays(SearchDays); day = day.AddDays(1))
            foreach (var time in TimesOn(day))
            {
                var at = ToInstant(day.ToDateTime(TimeOnly.MinValue) + time, zone);
                if (at > after)
                    return at;
            }
        return null;
    }
}

/// <summary>Tous les jours à la même heure.</summary>
public sealed record DailyRule : DayTimesRule
{
    public TimeOnly Time { get; init; }

    protected override IEnumerable<TimeSpan> TimesOn(DateOnly day) => [Time.ToTimeSpan()];

    public override string Describe() => Localizer.Instance.Format("Every day at {0}", ReminderText.Time(Time));
}

/// <summary>Certains jours de la semaine, à la même heure.</summary>
public sealed record WeeklyRule : DayTimesRule
{
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];

    public TimeOnly Time { get; init; }

    protected override IEnumerable<TimeSpan> TimesOn(DateOnly day) => Days.Contains(day.DayOfWeek) ? [Time.ToTimeSpan()] : [];

    public override string Describe()
    {
        var days = ReminderText.Week.Where(Days.Contains).ToList();
        var time = ReminderText.Time(Time);
        if (days.Count == ReminderText.Week.Count)
            return Localizer.Instance.Format("Every day at {0}", time);
        if (days.SequenceEqual(ReminderText.Workdays))
            return Localizer.Instance.Format("Every weekday at {0}", time);
        return Localizer.Instance.Format("Every {0} at {1}", ReminderText.List(days.Select(ReminderText.Day).ToList()), time);
    }

    public override string? Validate() => Days.Count == 0 ? Localizer.Instance["Tick at least one day."] : null;
}

/// <summary>Tous les mois, un jour donné ; jour absent du mois (31 en février) : dernier jour du mois.</summary>
public sealed record MonthlyRule : DayTimesRule
{
    public int Day { get; init; } = 1;

    public TimeOnly Time { get; init; }

    protected override IEnumerable<TimeSpan> TimesOn(DateOnly day) =>
        day.Day == Math.Min(Day, DateTime.DaysInMonth(day.Year, day.Month)) ? [Time.ToTimeSpan()] : [];

    public override string Describe()
    {
        var text = Localizer.Instance;
        var day = Day == 1 && text.IsFrench ? "1er" : Day.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var description = text.Format("Every month on day {0} at {1}", day, ReminderText.Time(Time));
        return Day > 28 ? description + text[" (or the last day of the month)"] : description;
    }

    public override string? Validate() => Day is < 1 or > 31 ? Localizer.Instance["The day of the month goes from 1 to 31."] : null;
}

public enum IntervalUnit
{
    Minutes,
    Hours,
}

/// <summary>
/// Toutes les X minutes ou X heures, comptées depuis minuit chaque jour, ou depuis le début de la plage horaire
/// facultative (bornes comprises), en dehors de laquelle rien ne sonne.
/// </summary>
public sealed record IntervalRule : DayTimesRule
{
    public int Count { get; init; } = 1;

    public IntervalUnit Unit { get; init; }

    /// <summary>Début de la plage horaire, avec <see cref="To"/> ; plage qui passe minuit si la fin est avant le début.</summary>
    public TimeOnly? From { get; init; }

    public TimeOnly? To { get; init; }

    private TimeSpan Step => Unit == IntervalUnit.Hours ? TimeSpan.FromHours(Count) : TimeSpan.FromMinutes(Count);

    protected override IEnumerable<TimeSpan> TimesOn(DateOnly day)
    {
        if (Count < 1)
            yield break;
        var (start, end, last) = From is { } from && To is { } to
            ? (from.ToTimeSpan(), to > from ? to.ToTimeSpan() : to.ToTimeSpan() + TimeSpan.FromDays(1), true)
            : (TimeSpan.Zero, TimeSpan.FromDays(1), false);
        for (var time = start; time < end || (last && time == end); time += Step)
            yield return time;
    }

    public override string Describe()
    {
        var text = Localizer.Instance;
        var every = (Unit, Count) switch
        {
            (IntervalUnit.Hours, 1) => text["Every hour"],
            (IntervalUnit.Hours, _) => text.Format("Every {0} hours", Count),
            (_, 1) => text["Every minute"],
            _ => text.Format("Every {0} minutes", Count),
        };
        return From is { } from && To is { } to
            ? text.Format("{0}, from {1} to {2}", every, ReminderText.Time(from), ReminderText.Time(to))
            : every;
    }

    public override string? Validate()
    {
        var text = Localizer.Instance;
        if (Count < 1)
            return text["The interval must be at least 1."];
        if (Step > TimeSpan.FromDays(1))
            return text["The interval cannot exceed 24 hours."];
        if (From is not null && From == To)
            return text["The time range cannot start and end at the same time."];
        return null;
    }
}
