using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat.QuickActions;

/// <summary>
/// Menu des actions rapides (bouton éclair de la saisie) : commandes personnalisées rangées par origine, filtrées par le champ de recherche. Les commandes sont relues à chaque ouverture, hors du fil
/// de l'interface, sans surveillance des dossiers.
/// </summary>
public sealed class QuickActionsMenu(ChatViewModel chat) : ObservableObject
{
    private IReadOnlyList<CustomCommand> _all = [];
    private IReadOnlyList<CustomCommand> _items = [];
    private bool _isOpen;
    private string _query = "";
    private int _selectedIndex = -1;
    private int _version;

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetField(ref _isOpen, value);
    }

    /// <summary>Texte du champ de recherche : nom ou description qui le contient.</summary>
    public string Query
    {
        get => _query;
        set
        {
            if (SetField(ref _query, value ?? ""))
                Filter();
        }
    }

    /// <summary>Commandes affichées, dans l'ordre du menu.</summary>
    public IReadOnlyList<CustomCommand> Items
    {
        get => _items;
        private set => SetField(ref _items, value);
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set => SetField(ref _selectedIndex, value);
    }

    /// <summary>Gestion des commandes de la session (dossier de config et de projet du moment).</summary>
    public CustomCommandManager CreateManager() => new(chat.Input.ConfigDirectory, chat.Input.ProjectDirectory, PluginRepository.Current);

    /// <summary>Gestion de la dernière lecture, qui connaît les plugins modifiables des commandes affichées.</summary>
    public CustomCommandManager? Manager { get; private set; }

    /// <summary>Ouvre le menu (ou le ferme s'il l'est déjà), recherche vidée, commandes relues.</summary>
    public Task ToggleAsync()
    {
        if (!IsOpen)
            return OpenAsync();
        Close();
        return Task.CompletedTask;
    }

    public async Task OpenAsync()
    {
        _query = "";
        OnPropertyChanged(nameof(Query));
        IsOpen = true;
        await ReloadAsync();
    }

    /// <summary>
    /// Relit les commandes (après une création, une modification ou une suppression), affichées aussitôt ; celles des
    /// plugins modifiables sont marquées ensuite, quand les droits GitHub sont connus.
    /// </summary>
    public async Task ReloadAsync()
    {
        var version = ++_version;
        var manager = CreateManager();
        var commands = await Task.Run(manager.Read);
        if (version != _version)
            return;
        Manager = manager;
        _all = commands;
        Filter();
        await manager.LoadTargetsAsync();
        if (version != _version || manager.Targets.Count == 0)
            return;
        var selected = SelectedIndex;
        _all = manager.Mark(_all);
        Filter();
        SelectedIndex = Math.Min(selected, Items.Count - 1);
    }

    public void Close() => IsOpen = false;

    /// <summary>Clic sur une commande : elle part ; <paramref name="insertOnly"/> (Maj+clic) la met dans la saisie.</summary>
    public async Task RunAsync(CustomCommand command, bool insertOnly)
    {
        Close();
        // Vibe n'a pas les commandes "/" de Claude Code : il reçoit le prompt de la commande.
        var text = await chat.ExpandCommandAsync(command.Invocation);
        if (insertOnly)
        {
            chat.InsertCommand(text);
            return;
        }
        // L'appel tapé est passé à part : développé en prompt, il ne ressemble plus à la saisie sur une session Mistral.
        await chat.RunCommandAsync(text, command.Invocation);
    }

    private void Filter()
    {
        Items = CustomCommands.Matching(_all, _query);
        SelectedIndex = Items.Count > 0 ? 0 : -1;
    }
}
