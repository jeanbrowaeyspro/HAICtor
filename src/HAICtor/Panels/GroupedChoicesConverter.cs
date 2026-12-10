using System.Collections;
using System.Globalization;
using System.Windows.Data;

namespace HAICtor.Panels;

/// <summary>Liste de choix regroupés par leur propriété Group (fournisseur du modèle), pour une liste déroulante.</summary>
public sealed class GroupedChoicesConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not IList list)
            return value;
        var view = new ListCollectionView(list);
        view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
        return view;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
