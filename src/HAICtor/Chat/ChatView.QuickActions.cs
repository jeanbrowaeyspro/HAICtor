using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;

namespace HAICtor.Chat;

/// <summary>Actions rapides : bouton éclair, liste des commandes, formulaire et menu d'une commande.</summary>
public partial class ChatView
{
    private QuickActionsMenu? _watchedMenu;

    private QuickActionsMenu? Menu => (DataContext as ChatViewModel)?.QuickActions;

    private async void OnQuickActionsClick(object sender, RoutedEventArgs e)
    {
        if (Menu is not { } menu)
            return;
        Watch(menu);
        await menu.ToggleAsync();
        if (menu.IsOpen)
            QuickActionsSearch.Focus();
        else
            FocusInput();
    }

    /// <summary>Liste regroupée par origine, refaite à chaque changement des commandes affichées.</summary>
    private void Watch(QuickActionsMenu menu)
    {
        if (_watchedMenu == menu)
            return;
        if (_watchedMenu is not null)
            _watchedMenu.PropertyChanged -= OnMenuChanged;
        _watchedMenu = menu;
        menu.PropertyChanged += OnMenuChanged;
        ShowItems(menu);
    }

    private void OnMenuChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuickActionsMenu.Items) && sender is QuickActionsMenu menu)
            ShowItems(menu);
    }

    private void ShowItems(QuickActionsMenu menu)
    {
        QuickActionList.ItemsSource = CommandActions.Grouped(menu.Items);
    }

    /// <summary>Recherche : flèches pour choisir, Entrée envoie (Maj+Entrée : dans la saisie), Échap ferme.</summary>
    private void OnQuickActionsKeyDown(object sender, KeyEventArgs e)
    {
        if (Menu is not { } menu)
            return;
        switch (e.Key)
        {
            case Key.Down when menu.SelectedIndex < menu.Items.Count - 1:
                menu.SelectedIndex++;
                e.Handled = true;
                break;
            case Key.Up when menu.SelectedIndex > 0:
                menu.SelectedIndex--;
                e.Handled = true;
                break;
            case Key.Enter when menu.SelectedIndex >= 0 && menu.SelectedIndex < menu.Items.Count:
                e.Handled = true;
                Run(menu, menu.Items[menu.SelectedIndex], Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                break;
            case Key.Escape:
                e.Handled = true;
                menu.Close();
                FocusInput();
                break;
        }
    }

    private void OnQuickActionClick(object sender, MouseButtonEventArgs e)
    {
        if (Menu is not { } menu || (e.OriginalSource as FrameworkElement)?.DataContext is not CustomCommand command)
            return;
        e.Handled = true;
        Run(menu, command, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void Run(QuickActionsMenu menu, CustomCommand command, bool insertOnly)
    {
        menu.RunAsync(command, insertOnly).Forget();
        InputBox.Focus();
        InputBox.CaretIndex = InputBox.Text.Length;
    }

    private void OnQuickActionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QuickActionList.SelectedItem is { } item)
            QuickActionList.ScrollIntoView(item);
    }

    /// <summary>Flèche d'Envoyer : menu des autres envois, question rapide grisée sans saisie ou sans session lancée.</summary>
    private void OnSendOptionsClick(object sender, RoutedEventArgs e)
    {
        if (SendOptionsButton.ContextMenu is not { } menu)
            return;
        OnSendOptionsMenuOpening(sender, null);
        menu.PlacementTarget = SendOptionsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void OnSendOptionsMenuOpening(object sender, ContextMenuEventArgs? e) =>
        SideQuestionItem.IsEnabled = DataContext is ChatViewModel chat && chat.CanAskSideQuestion && chat.Draft.Trim().Length > 0;

    private void OnSideQuestionItemClick(object sender, RoutedEventArgs e)
    {
        (DataContext as ChatViewModel)?.AskSideQuestionCommand.Execute(null);
        FocusInput();
    }

    /// <summary>Clic dans la saisie : le menu se ferme.</summary>
    private void OnInputFocused(object sender, KeyboardFocusChangedEventArgs e) => Menu?.Close();

    private async void OnNewCommandClick(object sender, RoutedEventArgs e) => await EditCommandAsync(new CustomCommandForm());

    /// <summary>"Créer une commande" d'une bulle : formulaire rempli avec le texte du message, sans ses pièces jointes.</summary>
    private async void OnCreateCommandFromMessageClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ChatPromptItem prompt)
            await EditCommandAsync(new CustomCommandForm(prompt.Text));
    }

    /// <summary>Clic droit sur une commande : Modifier, Déplacer vers, Ouvrir le fichier, Supprimer.</summary>
    private void OnQuickActionRightClick(object sender, MouseButtonEventArgs e)
    {
        if (Menu is not { Manager: { } manager } menu || (e.OriginalSource as FrameworkElement)?.DataContext is not CustomCommand command)
            return;
        e.Handled = true;
        var context = CommandActions.Menu(command, manager, () => ReloadAsync(menu));
        context.PlacementTarget = e.OriginalSource as UIElement;
        context.IsOpen = true;
    }

    private async Task EditCommandAsync(CustomCommandForm form)
    {
        if (Menu is not { } menu)
            return;
        Watch(menu);
        if (await CommandActions.EditAsync(form, menu.CreateManager()))
            await ReloadAsync(menu);
    }

    private static Task ReloadAsync(QuickActionsMenu menu) => menu.IsOpen ? menu.ReloadAsync() : Task.CompletedTask;
}
