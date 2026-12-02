using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat.QuickActions;

/// <summary>
/// Formulaire d'une commande personnalisée : nouvelle (vide, ou remplie avec le texte d'un message envoyé) ou
/// modifiée. Emplacement au choix (personnelle, projet, plugin modifiable), expliqué par une phrase ; le changer pour
/// une commande modifiée la déplace.
/// </summary>
public sealed class CustomCommandForm : ObservableObject
{
    private string _name;
    private string _description;
    private string _instructions;
    private CommandLocation _location = CommandLocation.Personal;
    private IReadOnlyList<CommandLocation> _locations = [CommandLocation.Personal];

    /// <param name="editing">Commande modifiée, null pour une nouvelle.</param>
    public CustomCommandForm(string instructions = "", CustomCommand? editing = null)
    {
        Editing = editing;
        _name = editing?.Name ?? "";
        _description = editing?.Description ?? "";
        _instructions = editing is null ? instructions : CustomCommands.Instructions(editing);
    }

    /// <summary>Emplacements proposés par <paramref name="manager"/>, celui de la commande modifiée choisi.</summary>
    public void Use(CustomCommandManager manager)
    {
        Locations = manager.Locations;
        Location = Editing is { } editing && manager.LocationOf(editing) is { } current
            ? current
            : Locations.Contains(Location) ? Location : CommandLocation.Personal;
    }

    public CustomCommand? Editing { get; }

    public bool IsNew => Editing is null;

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value ?? ""))
                OnPropertyChanged(nameof(IsValid));
        }
    }

    public string Description
    {
        get => _description;
        set => SetField(ref _description, value ?? "");
    }

    public string Instructions
    {
        get => _instructions;
        set
        {
            if (SetField(ref _instructions, value ?? ""))
                OnPropertyChanged(nameof(IsValid));
        }
    }

    public IReadOnlyList<CommandLocation> Locations
    {
        get => _locations;
        private set => SetField(ref _locations, value);
    }

    public CommandLocation Location
    {
        get => _location;
        set
        {
            if (SetField(ref _location, value ?? CommandLocation.Personal))
                OnPropertyChanged(nameof(Help));
        }
    }

    /// <summary>Phrase qui explique l'emplacement choisi.</summary>
    public string Help => Location.Help;

    /// <summary>Nom accepté et instructions non vides : le bouton d'enregistrement sert.</summary>
    public bool IsValid => CustomCommands.IsValidName(Name.Trim()) && Instructions.Trim().Length > 0;

    /// <summary>Écrit la commande à son emplacement (dépôt du plugin compris).</summary>
    public Task<CommandResult> SaveAsync(CustomCommandManager manager) =>
        manager.SaveAsync(Location, Name.Trim(), Description.Trim(), Instructions, Editing);
}
