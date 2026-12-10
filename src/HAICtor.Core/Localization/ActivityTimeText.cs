using System.Globalization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Localization;

/// <summary>
/// Heure d'une activité dite simplement : "il y a 12 s", "il y a 4 min" jusqu'à 10 min, puis "à 14:32" le jour même,
/// "hier à 14:32", et "le 18 novembre 2026 à 14:32" au-delà.
/// </summary>
public static class ActivityTimeText
{
    /// <summary>Durée pendant laquelle l'heure est dite relativement à maintenant.</summary>
    public static readonly TimeSpan RelativeLimit = TimeSpan.FromMinutes(10);

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    /// <param name="compact">Date en chiffres ("le 30/09/2025 à 23:59") pour un champ étroit (barre de session).</param>
    public static string Format(DateTimeOffset at, DateTimeOffset now, bool compact = false)
    {
        var text = Localizer.Instance;
        var elapsed = now - at;
        if (elapsed < TimeSpan.FromMinutes(1))
            return text.Format("{0} s ago", Math.Max(0, (int)elapsed.TotalSeconds));
        if (elapsed < RelativeLimit)
            return text.Format("{0} min ago", (int)elapsed.TotalMinutes);
        var local = at.ToLocalTime();
        var today = now.ToLocalTime().Date;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == today)
            return text.Format("at {0}", time);
        if (local.Date == today.AddDays(-1))
            return text.Format("yesterday at {0}", time);
        var date = local.ToString(compact ? "dd/MM/yyyy" : "d MMMM yyyy", text.IsFrench ? French : English);
        return text.Format("on {0} at {1}", date, time);
    }
}

/// <summary>
/// Horloge commune des heures d'activité affichées : un seul battement par seconde (donné par l'application) fait
/// vieillir tous les textes "il y a ...".
/// </summary>
public sealed class ActivityClock : ObservableObject
{
    public static ActivityClock Instance { get; } = new();

    private DateTimeOffset _now = DateTimeOffset.Now;

    public DateTimeOffset Now
    {
        get => _now;
        private set => SetField(ref _now, value);
    }

    public void Tick() => Now = DateTimeOffset.Now;
}
