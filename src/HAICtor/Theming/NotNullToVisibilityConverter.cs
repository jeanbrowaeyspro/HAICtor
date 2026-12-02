using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace HAICtor.Theming;

/// <summary>Visible quand la valeur existe, réduit sinon : un bouton dont l'action peut être absente.</summary>
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
