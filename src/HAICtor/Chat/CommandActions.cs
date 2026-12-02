using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Dialogs;
using HAICtor.Panels;

namespace HAICtor.Chat;

/// <summary>
/// Actions sur une commande personnalisée, communes au menu des actions rapides et à l'onglet Commandes : Modifier,
/// Déplacer vers, Ouvrir le fichier, Supprimer. Fenêtre d'attente pendant un envoi au dépôt d'un plugin.
/// </summary>
public static class CommandActions
{
    /// <summary>Menu d'une commande ; <paramref name="changed"/> est attendu après une modification réussie.</summary>
    public static ContextMenu Menu(CustomCommand command, CustomCommandManager manager, Func<Task> changed)
    {
        var tr = Localizer.Instance;
        var menu = new ContextMenu();
        if (command.IsEditable)
            menu.Items.Add(Item(tr["Edit"], async () => await Done(await EditAsync(new CustomCommandForm(editing: command), manager), changed)));
        if (MoveItem(command, manager, changed) is { } move)
            menu.Items.Add(move);
        menu.Items.Add(Item(tr["Open file"], () => ShellLauncher.Open(command.File)));
        if (command.IsEditable)
            menu.Items.Add(Item(tr["Delete"], async () => await Done(await DeleteAsync(command, manager), changed)));
        return menu;
    }

    /// <summary>Sous-menu "Déplacer vers" : les autres emplacements, null si la commande ne se déplace pas.</summary>
    public static MenuItem? MoveItem(CustomCommand command, CustomCommandManager manager, Func<Task> changed)
    {
        if (!command.IsEditable || manager.LocationOf(command) is not { } current)
            return null;
        var item = new MenuItem { Header = Localizer.Instance["Move to"] };
        foreach (var location in manager.Locations.Where(location => location != current))
            item.Items.Add(Item(location.Label, async () => await Done(await MoveAsync(command, location, manager), changed)));
        return item.Items.Count > 0 ? item : null;
    }

    public static Task<bool> EditAsync(CustomCommandForm form, CustomCommandManager manager) => CustomCommandDialog.ShowAsync(form, manager);

    public static async Task<bool> MoveAsync(CustomCommand command, CommandLocation destination, CustomCommandManager manager)
    {
        var title = Localizer.Instance["Move command"];
        return Report(title, await ProgressDialog.RunAsync(title, WaitMessage(destination, manager.LocationOf(command)), () => manager.MoveAsync(command, destination)));
    }

    /// <summary>Suppression après confirmation : Corbeille, ou retrait du dépôt du plugin.</summary>
    public static async Task<bool> DeleteAsync(CustomCommand command, CustomCommandManager manager)
    {
        var tr = Localizer.Instance;
        var title = tr["Delete command"];
        var question = command.Origin == CustomCommandOrigin.Plugin
            ? tr.Format("Delete the command {0}? It is removed from the plugin repository, for everyone who installs it.", command.Invocation)
            : tr.Format("Delete the command {0}? Its file goes to the Recycle Bin.", command.Invocation);
        if (!new WpfDialogs().AskYesNo(title, question))
            return false;
        return Report(title, await ProgressDialog.RunAsync(title, WaitMessage(manager.LocationOf(command)), () => manager.DeleteAsync(command)));
    }

    /// <summary>Message d'attente : publication si un plugin est touché, écriture sinon.</summary>
    public static string WaitMessage(params CommandLocation?[] locations) => Localizer.Instance[
        locations.Any(location => location?.Plugin is not null) ? "Publishing to the plugin repository..." : "Writing the command..."];

    /// <summary>Affiche l'erreur ou le message de fin ; vrai si l'action a réussi.</summary>
    public static bool Report(string title, CommandResult result)
    {
        if (result.Message is { } message)
            new WpfDialogs().ShowError(title, message);
        return result.Succeeded;
    }

    /// <summary>Commandes regroupées par emplacement : personnelles, projet, ou nom du plugin.</summary>
    public static ListCollectionView Grouped(IEnumerable<CustomCommand> commands)
    {
        var view = new ListCollectionView(commands.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(null, GroupLabel.Instance));
        return view;
    }

    private sealed class GroupLabel : IValueConverter
    {
        public static GroupLabel Instance { get; } = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is CustomCommand command
            ? command.Origin switch
            {
                CustomCommandOrigin.Personal => Localizer.Instance["Personal commands"],
                CustomCommandOrigin.Project => Localizer.Instance["Project commands"],
                _ => Localizer.Instance.Format("Plugin {0}", command.Plugin ?? ""),
            }
            : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private static Task Done(bool succeeded, Func<Task> changed) => succeeded ? changed() : Task.CompletedTask;

    private static MenuItem Item(string header, Action action) => Item(header, () =>
    {
        action();
        return Task.CompletedTask;
    });

    /// <summary>Entrée de menu dont l'action est attendue : un échec est journalisé et signalé, jamais perdu.</summary>
    private static MenuItem Item(string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                Log.Error($"Action {header} en échec", exception);
                new WpfDialogs().ShowError(header, exception.Message);
            }
        };
        return item;
    }
}
