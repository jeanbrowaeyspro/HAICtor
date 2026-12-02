using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.ViewModels;

namespace HAICtor.Panels;

/// <summary>
/// Barre d'état en bas de la fenêtre : jauges des limites de 5 h et de la semaine. Contexte de données :
/// <see cref="UsageBarViewModel"/>, recalculé régulièrement tant que la barre est affichée (remise à zéro passée).
/// </summary>
public partial class UsageBar : UserControl
{
    public UsageBar()
    {
        InitializeComponent();
        _ = new VisibleTimer(this, TimeSpan.FromSeconds(30), () => (DataContext as UsageBarViewModel)?.Refresh());
    }

    /// <summary>Clic sur les jauges : ouverture de la fenêtre Statistiques.</summary>
    public event EventHandler? StatisticsRequested;

    /// <summary>Clic sur la RAM : ouverture du détail de la mémoire.</summary>
    public event EventHandler? MemoryRequested;

    private void OnMemoryClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => MemoryRequested?.Invoke(this, EventArgs.Empty);

    private void OnGaugesClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => StatisticsRequested?.Invoke(this, EventArgs.Empty);
}
