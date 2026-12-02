using System.Windows;
using System.Windows.Controls;

namespace HAICtor.Sessions;

/// <summary>
/// Colonnes du tableau de la mémoire, partagées par l'en-tête et les lignes : flèche, nom (toute la place restante),
/// processus, barre, mémoire. <c>s:RamColumns.Apply="True"</c> sur une grille les lui donne.
/// </summary>
public static class RamColumns
{
    public static readonly DependencyProperty ApplyProperty = DependencyProperty.RegisterAttached("Apply", typeof(bool),
        typeof(RamColumns), new PropertyMetadata(false, OnApplyChanged));

    public static bool GetApply(Grid grid) => (bool)grid.GetValue(ApplyProperty);

    public static void SetApply(Grid grid, bool value) => grid.SetValue(ApplyProperty, value);

    private static readonly GridLength[] Widths =
        [new(20), new(1, GridUnitType.Star), new(80), new(180), new(80)];

    private static void OnApplyChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Grid grid || e.NewValue is not true)
            return;
        grid.ColumnDefinitions.Clear();
        foreach (var width in Widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
    }
}
