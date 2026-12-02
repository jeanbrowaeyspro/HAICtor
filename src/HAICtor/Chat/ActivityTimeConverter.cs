using System.Globalization;
using System.Windows.Data;
using HAICtor.Core.Localization;

namespace HAICtor.Chat;

/// <summary>
/// Heure d'un message ("il y a 5 min", "à 14:32"...) : liée à l'heure du message, à l'horloge commune
/// (<see cref="ActivityClock"/>) et à la langue, pour vieillir et se retraduire seule.
/// </summary>
public sealed class ActivityTimeConverter : IMultiValueConverter
{
    public static ActivityTimeConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [DateTimeOffset at, DateTimeOffset now, ..] ? ActivityTimeText.Format(at, now) : "";

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
