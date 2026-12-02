using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace HAICtor.Statistics;

/// <summary>Colonne de nombres alignés à droite : <c>&lt;stats:NumberColumn Header="..." Path="Tokens" Width="110" /&gt;</c>.</summary>
public sealed class NumberColumn : GridViewColumn
{
    private string _path = "";

    /// <summary>Propriété de la ligne affichée dans la colonne.</summary>
    public string Path
    {
        get => _path;
        set
        {
            _path = value;
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(value));
            text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            text.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
            CellTemplate = new DataTemplate { VisualTree = text };
        }
    }
}
