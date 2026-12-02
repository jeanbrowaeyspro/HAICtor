using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HAICtor.Core.ViewModels;

namespace HAICtor.Panels;

/// <summary>
/// Fiche du groupe, du projet ou de l'environnement sélectionné, affichée dans la zone centrale à la place du terminal.
/// Le contenu est préparé par <see cref="ItemDetails"/>.
/// </summary>
public partial class ItemDetailsPanel : UserControl
{
    private ItemDetails? _model;

    public ItemDetailsPanel() => InitializeComponent();

    /// <summary>Fiche affichée ; null : panneau masqué.</summary>
    public ItemDetails? Model
    {
        get => _model;
        set
        {
            _model = value;
            DataContext = value;
            Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>F2 sur la fiche : même saisie que le crayon du titre.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && _model?.RenameAction is { } rename)
        {
            rename.Command.Execute(null);
            e.Handled = true;
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (_model?.Folder is { } folder)
            ShellLauncher.Open(folder);
    }
}
