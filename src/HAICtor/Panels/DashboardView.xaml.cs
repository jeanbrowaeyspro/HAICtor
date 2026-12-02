using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using HAICtor.Core.Chat;
using HAICtor.Core.ViewModels;

namespace HAICtor.Panels;

/// <summary>
/// Tableau de bord des sessions, dans la zone centrale : trois bandes de cartes préparées par
/// <see cref="DashboardViewModel"/>. Les durées sont relues toutes les 15 s tant qu'il est affiché.
/// </summary>
public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
        _ = new VisibleTimer(this, TimeSpan.FromSeconds(15), () => (DataContext as DashboardViewModel)?.Tick());
    }

    /// <summary>Clic sur une carte hors bouton et champ de saisie : ouvre la session.</summary>
    private void OnCardClick(object sender, MouseButtonEventArgs e)
    {
        if (IsOnControl(e.OriginalSource as DependencyObject, (DependencyObject)sender))
            return;
        if ((sender as FrameworkElement)?.DataContext is DashboardCard card)
            card.OpenCommand.Execute(null);
    }

    /// <summary>"Répondre dans le terminal" sur une carte : la session s'ouvre, terminal affiché.</summary>
    private void OnCardButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button button || (sender as FrameworkElement)?.DataContext is not DashboardCard card)
            return;
        var terminal = button.DataContext switch
        {
            ChatPermissionItem permission => permission.TerminalCommand,
            ChatQuestionItem question => question.TerminalCommand,
            ChatMenuItem menu => menu.TerminalCommand,
            _ => null,
        };
        if (terminal is not null && button.Command == terminal)
            card.OpenCommand.Execute(null);
    }

    private static bool IsOnControl(DependencyObject? element, DependencyObject card)
    {
        for (; element is not null && element != card; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is ButtonBase or TextBoxBase)
                return true;
        return false;
    }
}
