using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HAICtor.Core.Diff;

namespace HAICtor.Panels;

/// <summary>
/// Onglet "Modifications" : diff non commité de la session affichée, fichier par fichier, et commentaires ligne par
/// ligne envoyés à Claude. La logique est dans <see cref="DiffViewModel"/>.
/// </summary>
public partial class DiffPanel : SessionPanel
{
    public DiffPanel() => InitializeComponent();

    protected override FrameworkElement NoSessionView => NoSessionText;

    protected override FrameworkElement SessionView => ChangesView;

    /// <summary>Modifications de la session affichée ; aucune session en cours : null.</summary>
    public DiffViewModel? Model
    {
        get => (DiffViewModel?)SessionModel;
        set => SessionModel = value;
    }

    /// <summary>Zone de commentaire ouverte par un clic : elle prend la saisie.</summary>
    private void OnCommentVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox box && box.IsVisible && box.DataContext is DiffLineItem { IsEditing: true })
            box.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => box.Focus());
    }

    /// <summary>Saisie quittée : la zone se referme si le commentaire est vide.</summary>
    private void OnCommentLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: DiffLineItem line })
            line.IsEditing = false;
    }
}
