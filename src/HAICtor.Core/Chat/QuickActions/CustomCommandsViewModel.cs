using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat.QuickActions;

/// <summary>
/// Onglet Commandes des Paramètres : commandes des trois emplacements de la session active, filtrées par la recherche.
/// Relues à l'ouverture de l'onglet et après chaque action, sans surveillance des dossiers.
/// </summary>
/// <param name="createManager">Gestion des commandes de la session active (son projet), ou sans projet.</param>
public sealed class CustomCommandsViewModel(Func<CustomCommandManager> createManager) : ObservableObject
{
    private IReadOnlyList<CustomCommand> _all = [];
    private IReadOnlyList<CustomCommand> _items = [];
    private CustomCommand? _selected;
    private string _query = "";
    private int _version;

    /// <summary>Gestion utilisée par la dernière lecture.</summary>
    public CustomCommandManager Manager { get; private set; } = createManager();

    public IReadOnlyList<CustomCommand> Items
    {
        get => _items;
        private set => SetField(ref _items, value);
    }

    /// <summary>Recherche : nom d'appel ou description qui la contient.</summary>
    public string Query
    {
        get => _query;
        set
        {
            if (SetField(ref _query, value ?? ""))
                Filter();
        }
    }

    public CustomCommand? Selected
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
                OnPropertyChanged(nameof(CanEdit));
        }
    }

    /// <summary>Commande choisie modifiable, déplaçable et supprimable.</summary>
    public bool CanEdit => Selected?.IsEditable == true;

    /// <summary>Aucun plugin modifiable : la phrase qui renvoie à la connexion GitHub s'affiche.</summary>
    public bool HasNoPluginTarget => Manager.Targets.Count == 0;

    /// <summary>Emplacements où déplacer la commande choisie.</summary>
    public IReadOnlyList<CommandLocation> MoveTargets =>
        Selected is { IsEditable: true } command ? Manager.Locations.Where(location => location != Manager.LocationOf(command)).ToList() : [];

    /// <summary>Relit les commandes et les plugins modifiables ; la commande choisie reste choisie si elle existe encore.</summary>
    public async Task LoadAsync()
    {
        var version = ++_version;
        var manager = createManager();
        await manager.LoadTargetsAsync();
        var commands = await Task.Run(manager.Read);
        if (version != _version)
            return;
        var selected = Selected?.File;
        Manager = manager;
        _all = commands;
        OnPropertyChanged(nameof(HasNoPluginTarget));
        Filter();
        Selected = Items.FirstOrDefault(command => string.Equals(command.File, selected, StringComparison.OrdinalIgnoreCase));
    }

    private void Filter() => Items = CustomCommands.Matching(_all, _query);
}
