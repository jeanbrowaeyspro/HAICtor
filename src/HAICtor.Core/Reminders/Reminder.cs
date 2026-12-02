using System.Text.Json.Serialization;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Reminders;

/// <summary>Rappel programmé : texte, répétition, bornes de dates, son, et son état d'échéance.</summary>
public sealed class Reminder
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Text { get; set; } = "";

    /// <summary>Première ligne du texte, pour la liste et l'info-bulle de la cloche.</summary>
    [JsonIgnore]
    public string FirstLine => Text.Split('\n')[0].TrimEnd('\r');

    public ReminderRule Rule { get; set; } = new DailyRule { Time = new TimeOnly(9, 0) };

    /// <summary>Premier jour où le rappel peut sonner (compris), facultatif.</summary>
    public DateOnly? StartDate { get; set; }

    /// <summary>Dernier jour où le rappel peut sonner (compris), facultatif.</summary>
    public DateOnly? EndDate { get; set; }

    /// <summary>Son de cloche quand le rappel sonne.</summary>
    public bool Bell { get; set; } = true;

    public bool Active { get; set; } = true;

    /// <summary>Prochaine échéance de la répétition, toujours dans le futur une fois le rappel traité.</summary>
    public DateTimeOffset? NextDue { get; set; }

    /// <summary>Heure prévue de l'échéance qui a sonné et n'est pas encore acquittée (bandeau affiché ou rappel reporté).</summary>
    public DateTimeOffset? Pending { get; set; }

    /// <summary>Le rappel reporté sonne de nouveau à cet instant.</summary>
    public DateTimeOffset? SnoozedUntil { get; set; }

    /// <summary>Instant où le rappel doit sonner : report en cours, sinon prochaine échéance ; null s'il est désactivé.</summary>
    [JsonIgnore]
    public DateTimeOffset? Due => Active ? SnoozedUntil ?? NextDue : null;

    /// <summary>Première échéance strictement après <paramref name="after"/>, dans les bornes de dates.</summary>
    public DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone)
    {
        if (StartDate is { } start)
        {
            var first = ReminderRule.ToInstant(start.ToDateTime(TimeOnly.MinValue), zone).AddTicks(-1);
            if (first > after)
                after = first;
        }
        var next = Rule.NextAfter(after, zone);
        return next is { } at && EndDate is { } end && DateOnly.FromDateTime(ReminderText.Local(at, zone)) > end ? null : next;
    }

    /// <summary>Prochaines échéances après un instant (aperçu du formulaire).</summary>
    public IReadOnlyList<DateTimeOffset> Upcoming(DateTimeOffset after, TimeZoneInfo zone, int count)
    {
        var list = new List<DateTimeOffset>(count);
        while (list.Count < count && NextAfter(after, zone) is { } next)
        {
            list.Add(next);
            after = next;
        }
        return list;
    }

    /// <summary>Répétition et bornes en clair : "Tous les jours à 9 h 00, jusqu'au mardi 30 juin 2026".</summary>
    public string Describe()
    {
        var text = Localizer.Instance;
        var description = Rule.Describe();
        if (StartDate is { } start)
            description = text.Format("{0}, from {1}", description, ReminderText.Date(start));
        if (EndDate is { } end)
            description = text.Format("{0}, until {1}", description, ReminderText.Date(end));
        return description;
    }

    /// <summary>Erreur de saisie (texte traduit), null si le rappel peut être enregistré.</summary>
    public string? Validate(DateTimeOffset now, TimeZoneInfo zone)
    {
        var text = Localizer.Instance;
        if (string.IsNullOrWhiteSpace(Text))
            return text["Enter the reminder text."];
        if (Rule.Validate() is { } error)
            return error;
        if (StartDate > EndDate)
            return text["The end date is before the start date."];
        return NextAfter(now, zone) is null ? text["This reminder would never ring."] : null;
    }

    /// <summary>Copie indépendante (la répétition est immuable).</summary>
    public Reminder Copy() => (Reminder)MemberwiseClone();
}

/// <summary>Rappels enregistrés dans reminders.json (dossier des données de HAICtor, synchronisé sans l'état d'échéance).</summary>
public sealed class ReminderStore(string path)
{
    public List<Reminder> Load() => JsonFile.Load(path, () => new ReminderFile()).Reminders;

    public void Save(IEnumerable<Reminder> reminders) => JsonFile.Save(path, new ReminderFile { Reminders = [.. reminders] });

    internal sealed class ReminderFile
    {
        public List<Reminder> Reminders { get; set; } = [];
    }
}
