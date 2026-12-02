using System.Globalization;
using System.Text.RegularExpressions;
using HAICtor.Core.Localization;

namespace HAICtor.Core.Reminders;

/// <summary>Heures, dates et jours des rappels écrits dans la langue de l'interface, et lecture d'une heure saisie.</summary>
public static partial class ReminderText
{
    /// <summary>Jours de la semaine dans l'ordre d'affichage, du lundi au dimanche.</summary>
    public static readonly IReadOnlyList<DayOfWeek> Week =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday,
        DayOfWeek.Saturday, DayOfWeek.Sunday,
    ];

    /// <summary>Jours ouvrés, du lundi au vendredi.</summary>
    public static readonly IReadOnlyList<DayOfWeek> Workdays = Week.Take(5).ToArray();

    private static CultureInfo Culture => CultureInfo.GetCultureInfo(Localizer.Instance.IsFrench ? "fr-FR" : "en-US");

    /// <summary>Heure : "9 h 00" en français, "9:00" en anglais.</summary>
    public static string Time(TimeOnly time) => Localizer.Instance.Format("{0}:{1:00}", time.Hour, time.Minute);

    /// <summary>Heure telle qu'elle se saisit : "09:00".</summary>
    public static string Input(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Day(DayOfWeek day) => Culture.DateTimeFormat.GetDayName(day);

    /// <summary>Date complète : "lundi 16 novembre 2026".</summary>
    public static string Date(DateOnly date) => date.ToString("dddd d MMMM yyyy", Culture);

    /// <summary>Date et heure locales : "lundi 16 novembre 2026 à 9 h 00".</summary>
    public static string Moment(DateOnly date, TimeOnly time) => Localizer.Instance.Format("{0} at {1}", Date(date), Time(time));

    /// <summary>Instant écrit à l'heure du fuseau donné.</summary>
    public static string Moment(DateTimeOffset moment, TimeZoneInfo zone)
    {
        var local = Local(moment, zone);
        return Moment(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local));
    }

    /// <summary>Heure locale d'un instant dans le fuseau donné.</summary>
    public static DateTime Local(DateTimeOffset moment, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(moment, zone).DateTime;

    /// <summary>Liste en clair : "lundi, mercredi et vendredi".</summary>
    public static string List(IReadOnlyList<string> items) => items.Count <= 1
        ? string.Concat(items)
        : Localizer.Instance.Format("{0} and {1}", string.Join(", ", items.Take(items.Count - 1)), items[^1]);

    /// <summary>Lit une heure saisie : "9", "9h", "9 h 30", "9:30", "09.30".</summary>
    public static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        var match = TimePattern().Match(text ?? "");
        if (!match.Success)
            return false;
        var hour = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minute = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (hour > 23 || minute > 59)
            return false;
        time = new TimeOnly(hour, minute);
        return true;
    }

    [GeneratedRegex(@"^\s*(\d{1,2})\s*(?:[:hH.]\s*(\d{2})?)?\s*$")]
    private static partial Regex TimePattern();
}
