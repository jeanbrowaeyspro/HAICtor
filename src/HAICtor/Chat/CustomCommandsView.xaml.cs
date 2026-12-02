using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Diagnostics;
using HAICtor.Panels;

namespace HAICtor.Chat;

/// <summary>
/// Onglet Commandes des Paramètres : commandes regroupées par emplacement, recherche, et les actions du menu des
/// actions rapides (Nouvelle, Modifier, Déplacer vers, Ouvrir le fichier, Supprimer), plus Actualiser.
/// </summary>
public partial class CustomCommandsView : UserControl
{
    private readonly CustomCommandsViewModel _model;

    public CustomCommandsView(CustomCommandsViewModel model)
    {
        InitializeComponent();
        _model = model;
        DataContext = model;
        // Abonné seulement tant que la vue est affichée : le modèle ne garde pas une vue retirée.
        Loaded += (_, _) =>
        {
            _model.PropertyChanged += OnModelChanged;
            ShowItems();
        };
        Unloaded += (_, _) => _model.PropertyChanged -= OnModelChanged;
    }

    /// <summary>Onglet affiché : commandes et plugins modifiables relus.</summary>
    public void Activate() => _model.LoadAsync().Forget();

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CustomCommandsViewModel.Items))
            ShowItems();
    }

    private void ShowItems()
    {
        var selected = _model.Selected;
        List.ItemsSource = CommandActions.Grouped(_model.Items);
        List.SelectedItem = selected;
    }

    private Task ReloadAsync() => _model.LoadAsync();

    private async void OnNewClick(object sender, RoutedEventArgs e)
    {
        if (await CommandActions.EditAsync(new CustomCommandForm(), _model.Manager))
            await ReloadAsync();
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (_model.Selected is { IsEditable: true } command && await CommandActions.EditAsync(new CustomCommandForm(editing: command), _model.Manager))
            await ReloadAsync();
    }

    private void OnMoveClick(object sender, RoutedEventArgs e)
    {
        if (_model.Selected is not { } command || CommandActions.MoveItem(command, _model.Manager, ReloadAsync) is not { } move)
            return;
        var menu = new ContextMenu { PlacementTarget = MoveButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var item in move.Items.Cast<MenuItem>().ToList())
        {
            move.Items.Remove(item);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (_model.Selected is { } command)
            ShellLauncher.Open(command.File);
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_model.Selected is { IsEditable: true } command && await CommandActions.DeleteAsync(command, _model.Manager))
            await ReloadAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await ReloadAsync();

    /// <summary>Clic droit : le menu d'une commande, comme dans les actions rapides.</summary>
    private void OnListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (_model.Selected is not { } command)
            return;
        var menu = CommandActions.Menu(command, _model.Manager, ReloadAsync);
        menu.PlacementTarget = List;
        menu.IsOpen = true;
    }
}
