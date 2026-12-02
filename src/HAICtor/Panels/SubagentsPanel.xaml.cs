using System.Windows.Controls;
using HAICtor.Core.ViewModels;

namespace HAICtor.Panels;

/// <summary>
/// Onglet "Sous-agents" du volet droit (DataContext : <see cref="SubagentsPanelViewModel"/>). Une minuterie d'une
/// seconde fait avancer le temps écoulé des sous-agents en cours tant que l'onglet est affiché.
/// </summary>
public partial class SubagentsPanel : UserControl
{
    public SubagentsPanel()
    {
        InitializeComponent();
        _ = new VisibleTimer(this, TimeSpan.FromSeconds(1), () => (DataContext as SubagentsPanelViewModel)?.Tick());
    }
}
