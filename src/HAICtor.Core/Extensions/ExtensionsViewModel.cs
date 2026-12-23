using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sessions;
using HAICtor.Core.Sync;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Extensions;

/// <summary>Rubrique de l'onglet Extensions.</summary>
public enum ExtensionSection
{
    Plugins,
    Skills,
    Connectors,
}

/// <summary>Mode de transport d'un connecteur ajouté à la main.</summary>
public enum ConnectorTransport
{
    Http,
    Sse,
    Stdio,
}

/// <summary>Connecteur saisi par l'utilisateur : nom, transport, adresse (HTTP, SSE) ou ligne de commande (programme local).</summary>
public sealed record ConnectorForm(string Name, ConnectorTransport Transport, string Target);

/// <summary>Formulaire d'ajout d'un connecteur : Ajouter actif dès que le nom et l'adresse ou la commande sont saisis.</summary>
public sealed class ConnectorFormViewModel : ObservableObject
{
    private string _name = "";
    private ConnectorTransport _transport = ConnectorTransport.Http;
    private string _target = "";

    public string Name
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value ?? ""))
                OnPropertyChanged(nameof(IsValid));
        }
    }

    public ConnectorTransport Transport
    {
        get => _transport;
        set
        {
            if (SetField(ref _transport, value))
                OnPropertyChanged(nameof(TargetLabel));
        }
    }

    public string Target
    {
        get => _target;
        set
        {
            if (SetField(ref _target, value ?? ""))
                OnPropertyChanged(nameof(IsValid));
        }
    }

    /// <summary>Types proposés, libellés traduits.</summary>
    public IReadOnlyList<SessionChoice<ConnectorTransport>> Transports { get; } =
    [
        new(ConnectorTransport.Http, Localizer.Instance["Remote server (HTTP)"]),
        new(ConnectorTransport.Sse, Localizer.Instance["Remote server (SSE)"]),
        new(ConnectorTransport.Stdio, Localizer.Instance["Local program"]),
    ];

    /// <summary>Libellé du champ : adresse pour HTTP et SSE, ligne de commande pour un programme local.</summary>
    public string TargetLabel => Localizer.Instance[Transport == ConnectorTransport.Stdio ? "Command line" : "Address"];

    public bool IsValid => Name.Trim().Length > 0 && !Name.Any(char.IsWhiteSpace) && Target.Trim().Length > 0;

    public ConnectorForm ToForm() => new(Name.Trim(), Transport, Target.Trim());
}

/// <summary>Ligne de la liste des plugins : case Activé qui active ou désactive le plugin installé.</summary>
public sealed class PluginRow(PluginInfo plugin, Func<PluginRow, bool, Task> setEnabled) : ObservableObject
{
    private bool _isEnabled = plugin.IsEnabled;

    public PluginInfo Plugin => plugin;

    public string Name => plugin.Name;

    public string Marketplace => plugin.Marketplace;

    public string Version => plugin.Version ?? "";

    public string Description => plugin.Description;

    public bool IsInstalled => plugin.IsInstalled;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (plugin.IsInstalled && SetField(ref _isEnabled, value))
                setEnabled(this, value).Forget();
        }
    }

    /// <summary>Remet la case sans relancer Claude Code (changement refusé).</summary>
    public void ResetEnabled(bool value)
    {
        _isEnabled = value;
        OnPropertyChanged(nameof(IsEnabled));
    }
}

/// <summary>Ligne de la liste des connecteurs : type et état en clair.</summary>
public sealed class ConnectorRow(ConnectorInfo connector)
{
    public ConnectorInfo Connector => connector;

    public string Name => connector.IsClaudeAi ? connector.Name[ClaudeCodeFormat.Mcp.ClaudeAiPrefix.Length..] : connector.Name;

    public string Kind => connector.IsClaudeAi ? "claude.ai" : Localizer.Instance["Local"];

    public string Target => connector.Target;

    public string State => connector.State switch
    {
        ConnectorState.Connected => Localizer.Instance["Connected"],
        ConnectorState.Failed => Localizer.Instance["Connection failed"],
        ConnectorState.NeedsAuthentication => Localizer.Instance["Authentication required"],
        ConnectorState.PendingApproval => Localizer.Instance["Awaiting approval"],
        _ => connector.StateText,
    };

    public bool IsConnected => connector.State == ConnectorState.Connected;
}

/// <summary>Ligne de la liste des skills : origine en clair.</summary>
public sealed class SkillRow(SkillInfo skill)
{
    public SkillInfo Skill => skill;

    public string Name => skill.Name;

    public string Description => skill.Description;

    public string Origin => skill.Origin == SkillCatalog.UserOrigin
        ? Localizer.Instance["Personal"]
        : skill.IsEnabled ? skill.Origin : Localizer.Instance.Format("{0} (disabled)", skill.Origin);
}

/// <summary>
/// Onglet Extensions des Paramètres : plugins (installés et proposés par les marketplaces), skills et connecteurs,
/// lus par Claude Code et sur le disque à la première ouverture de l'onglet. Chaque action passe par la ligne de
/// commande de Claude Code, puis la liste est relue. Les changements valent pour les sessions lancées ensuite.
/// </summary>
public sealed class ExtensionsViewModel : ObservableObject
{
    /// <summary>Page de claude.ai où se gèrent ses connecteurs.</summary>
    public const string ClaudeAiConnectorsUrl = "https://claude.ai/settings/connectors";

    private readonly IClaudeExtensions _claude;
    private readonly IDialogs _dialogs;
    private readonly Func<ConnectorForm?> _askConnector;
    private readonly Action<string> _open;
    private readonly string _configDirectory;
    private IReadOnlyList<PluginRow> _allPlugins = [];
    private IReadOnlyList<SkillRow> _allSkills = [];
    private IReadOnlyList<ConnectorRow> _allConnectors = [];
    private ExtensionSection _section;
    private string _filter = "";
    private bool _showAvailable;
    private bool _isBusy;
    private string _status = "";
    private bool _loaded;
    private PluginRow? _selectedPlugin;
    private SkillRow? _selectedSkill;
    private ConnectorRow? _selectedConnector;

    /// <param name="askConnector">Formulaire d'ajout d'un connecteur, null si l'utilisateur annule.</param>
    /// <param name="open">Ouvre un fichier, un dossier ou une adresse avec le programme associé de Windows.</param>
    /// <param name="configDirectory">Dossier de config de Claude Code (skills de l'utilisateur).</param>
    public ExtensionsViewModel(IClaudeExtensions claude, IDialogs dialogs, Func<ConnectorForm?> askConnector, Action<string> open,
        string configDirectory)
    {
        _claude = claude;
        _dialogs = dialogs;
        _askConnector = askConnector;
        _open = open;
        _configDirectory = configDirectory;
        RefreshCommand = new RelayCommand(() => LoadAsync().Forget());
        InstallCommand = new RelayCommand(() => InstallAsync().Forget());
        UpdateCommand = new RelayCommand(() => OnSelectedPluginAsync(plugin => ["plugin", "update", plugin.Id]).Forget());
        UninstallCommand = new RelayCommand(() => UninstallAsync().Forget());
        AddMarketplaceCommand = new RelayCommand(() => AddMarketplaceAsync().Forget());
        UpdateMarketplacesCommand = new RelayCommand(() => RunAndReloadAsync(["plugin", "marketplace", "update"]).Forget());
        OpenSkillCommand = new RelayCommand(() => OpenSkill(folder: false));
        OpenSkillFolderCommand = new RelayCommand(() => OpenSkill(folder: true));
        AddConnectorCommand = new RelayCommand(() => AddConnectorAsync().Forget());
        RemoveConnectorCommand = new RelayCommand(() => RemoveConnectorAsync().Forget());
        ManageClaudeAiConnectorsCommand = new RelayCommand(() => _open(ClaudeAiConnectorsUrl));
    }

    public ExtensionSection Section
    {
        get => _section;
        set
        {
            if (!SetField(ref _section, value))
                return;
            OnPropertyChanged(nameof(IsPluginsSection));
            OnPropertyChanged(nameof(IsSkillsSection));
            OnPropertyChanged(nameof(IsConnectorsSection));
        }
    }

    public bool IsPluginsSection
    {
        get => Section == ExtensionSection.Plugins;
        set
        {
            if (value)
                Section = ExtensionSection.Plugins;
        }
    }

    public bool IsSkillsSection
    {
        get => Section == ExtensionSection.Skills;
        set
        {
            if (value)
                Section = ExtensionSection.Skills;
        }
    }

    public bool IsConnectorsSection
    {
        get => Section == ExtensionSection.Connectors;
        set
        {
            if (value)
                Section = ExtensionSection.Connectors;
        }
    }

    /// <summary>Texte cherché dans le nom, la description, la marketplace ou l'origine, sans tenir compte de la casse.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetField(ref _filter, value ?? ""))
                RaiseLists();
        }
    }

    /// <summary>Montrer aussi les plugins proposés par les marketplaces et pas encore installés.</summary>
    public bool ShowAvailable
    {
        get => _showAvailable;
        set
        {
            if (SetField(ref _showAvailable, value))
                OnPropertyChanged(nameof(Plugins));
        }
    }

    public IReadOnlyList<PluginRow> Plugins =>
        _allPlugins.Where(row => (row.IsInstalled || ShowAvailable) && Matches(row.Name, row.Marketplace, row.Description)).ToList();

    public IReadOnlyList<SkillRow> Skills => _allSkills.Where(row => Matches(row.Name, row.Origin, row.Description)).ToList();

    public IReadOnlyList<ConnectorRow> Connectors => _allConnectors.Where(row => Matches(row.Name, row.Kind, row.Target)).ToList();

    public PluginRow? SelectedPlugin
    {
        get => _selectedPlugin;
        set
        {
            if (SetField(ref _selectedPlugin, value))
                RaiseSelection();
        }
    }

    public SkillRow? SelectedSkill
    {
        get => _selectedSkill;
        set
        {
            if (SetField(ref _selectedSkill, value))
                RaiseSelection();
        }
    }

    public ConnectorRow? SelectedConnector
    {
        get => _selectedConnector;
        set
        {
            if (SetField(ref _selectedConnector, value))
                RaiseSelection();
        }
    }

    public bool CanInstall => !IsBusy && SelectedPlugin is { IsInstalled: false };

    public bool CanChangeInstalled => !IsBusy && SelectedPlugin is { IsInstalled: true };

    public bool HasSkillSelection => SelectedSkill is not null;

    /// <summary>Seuls les connecteurs locaux se suppriment ici, ceux de claude.ai sur claude.ai.</summary>
    public bool CanRemoveConnector => !IsBusy && SelectedConnector is { Connector.IsClaudeAi: false };

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value))
                return;
            OnPropertyChanged(nameof(IsIdle));
            RaiseSelection();
        }
    }

    public bool IsIdle => !IsBusy;

    /// <summary>Opération en cours, vide sinon.</summary>
    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand InstallCommand { get; }
    public RelayCommand UpdateCommand { get; }
    public RelayCommand UninstallCommand { get; }
    public RelayCommand AddMarketplaceCommand { get; }
    public RelayCommand UpdateMarketplacesCommand { get; }
    public RelayCommand OpenSkillCommand { get; }
    public RelayCommand OpenSkillFolderCommand { get; }
    public RelayCommand AddConnectorCommand { get; }
    public RelayCommand RemoveConnectorCommand { get; }
    public RelayCommand ManageClaudeAiConnectorsCommand { get; }

    /// <summary>Onglet affiché : lit les listes la première fois.</summary>
    public Task ActivateAsync()
    {
        if (_loaded)
            return Task.CompletedTask;
        _loaded = true;
        return LoadAsync();
    }

    /// <summary>Relit plugins, skills et connecteurs (plugins et connecteurs en parallèle, quelques secondes chacun).</summary>
    public async Task LoadAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        Status = Localizer.Instance["Reading plugins, skills and connectors..."];
        try
        {
            var pluginsTask = _claude.RunAsync(ClaudeExtensions.ListPlugins);
            var connectorsTask = _claude.RunAsync(ClaudeExtensions.ListConnectors);
            var plugins = ClaudeExtensions.ParsePlugins((await pluginsTask).Output);
            var skills = await Task.Run(() => SkillCatalog.Read(_configDirectory, plugins));
            var connectors = ClaudeExtensions.ParseConnectors((await connectorsTask).Output);
            // Un plugin de la source commune des agents se règle dans sa rubrique : Claude Code ne sait pas le retirer.
            _allPlugins = plugins.Where(plugin => !IsShared(plugin)).Select(plugin => new PluginRow(plugin, SetEnabledAsync))
                .OrderBy(row => !row.IsInstalled).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _allSkills = skills.Select(skill => new SkillRow(skill)).ToList();
            _allConnectors = connectors.Select(connector => new ConnectorRow(connector))
                .OrderBy(row => row.Connector.IsClaudeAi).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
            SelectedPlugin = null;
            SelectedSkill = null;
            SelectedConnector = null;
            RaiseLists();
        }
        finally
        {
            Status = "";
            IsBusy = false;
        }
    }

    private async Task SetEnabledAsync(PluginRow row, bool enabled)
    {
        if (!await RunAsync(InstalledPluginArguments(enabled ? "enable" : "disable", row.Plugin)))
            row.ResetEnabled(!enabled);
        else
            await ReloadAsync();
    }

    private async Task InstallAsync()
    {
        if (SelectedPlugin is { IsInstalled: false } row)
            await RunAndReloadAsync(["plugin", "install", row.Plugin.Id]);
    }

    private bool IsShared(PluginInfo plugin) => plugin.Marketplace == Chat.Input.SlashCommandCatalog.LinkedMarketplace
        && Providers.Common.Plugins.FolderLink.TargetOf(Path.Combine(_configDirectory, "skills", plugin.Name)) is not null;

    private async Task UninstallAsync()
    {
        if (SelectedPlugin is not { IsInstalled: true } row
            || !_dialogs.Confirm(Localizer.Instance["Extensions"], Localizer.Instance.Format("Uninstall the plugin {0}?", row.Name)))
            return;
        await RunAndReloadAsync(InstalledPluginArguments("uninstall", row.Plugin));
    }

    /// <summary>Arguments d'une opération sur un plugin installé, avec sa portée s'il en a une.</summary>
    private static List<string> InstalledPluginArguments(string operation, PluginInfo plugin)
    {
        var arguments = new List<string> { "plugin", operation, plugin.Id };
        if (plugin.Scope is { Length: > 0 } scope)
            arguments.AddRange(["--scope", scope]);
        return arguments;
    }

    private Task OnSelectedPluginAsync(Func<PluginInfo, IReadOnlyList<string>> arguments) =>
        SelectedPlugin is { IsInstalled: true } row ? RunAndReloadAsync(arguments(row.Plugin)) : Task.CompletedTask;

    private async Task AddMarketplaceAsync()
    {
        var source = _dialogs.AskText(Localizer.Instance["Add a marketplace"],
            Localizer.Instance["GitHub repository (owner/repo), Git address or folder:"], "");
        if (!string.IsNullOrWhiteSpace(source))
            await RunAndReloadAsync(["plugin", "marketplace", "add", source.Trim()]);
    }

    private async Task AddConnectorAsync()
    {
        if (_askConnector() is not { } form)
            return;
        var arguments = new List<string> { "mcp", "add", "--scope", "user" };
        if (form.Transport == ConnectorTransport.Stdio)
            arguments.AddRange([form.Name.Trim(), "--", .. CommandLine.Split(form.Target)]);
        else
            arguments.AddRange(["--transport", form.Transport == ConnectorTransport.Sse ? "sse" : "http", form.Name.Trim(), form.Target.Trim()]);
        await RunAndReloadAsync(arguments);
    }

    private async Task RemoveConnectorAsync()
    {
        if (SelectedConnector is not { Connector.IsClaudeAi: false } row
            || !_dialogs.Confirm(Localizer.Instance["Extensions"], Localizer.Instance.Format("Remove the connector {0}?", row.Name)))
            return;
        await RunAndReloadAsync(["mcp", "remove", row.Connector.Name]);
    }

    private void OpenSkill(bool folder)
    {
        if (SelectedSkill is { } row)
            _open(folder ? Path.GetDirectoryName(row.Skill.File)! : row.Skill.File);
    }

    private async Task RunAndReloadAsync(IReadOnlyList<string> arguments)
    {
        if (await RunAsync(arguments))
            await ReloadAsync();
    }

    /// <summary>Opération réussie : listes relues, et les sessions en cours sont prévenues (<see cref="PluginsChanged"/>).</summary>
    private Task ReloadAsync()
    {
        _loaded = true;
        PluginsChanged?.Invoke(this, EventArgs.Empty);
        return LoadAsync();
    }

    /// <summary>Plugin, marketplace ou connecteur ajouté, mis à jour, activé, désactivé ou retiré.</summary>
    public event EventHandler? PluginsChanged;

    /// <summary>Lance Claude Code avec l'opération affichée, montre son message d'erreur en cas d'échec ; vrai si réussi.</summary>
    private async Task<bool> RunAsync(IReadOnlyList<string> arguments)
    {
        if (IsBusy)
            return false;
        IsBusy = true;
        Status = Localizer.Instance.Format("Running: claude {0}", string.Join(' ', arguments));
        ProcessResult result;
        try
        {
            result = await _claude.RunAsync(arguments);
        }
        finally
        {
            Status = "";
            IsBusy = false;
        }
        if (!result.Succeeded)
        {
            var message = string.Join(Environment.NewLine, new[] { result.Errors.Trim(), result.Output.Trim() }.Where(text => text.Length > 0));
            _dialogs.ShowError(Localizer.Instance["Extensions"],
                message.Length > 0 ? message : Localizer.Instance.Format("Claude Code stopped without finishing ({0}).", result.ExitCode?.ToString() ?? "timeout"));
        }
        return result.Succeeded;
    }

    private bool Matches(params string[] texts) =>
        Filter.Trim() is not { Length: > 0 } filter || texts.Any(text => text.Contains(filter, StringComparison.OrdinalIgnoreCase));

    private void RaiseLists()
    {
        OnPropertyChanged(nameof(Plugins));
        OnPropertyChanged(nameof(Skills));
        OnPropertyChanged(nameof(Connectors));
    }

    private void RaiseSelection()
    {
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanChangeInstalled));
        OnPropertyChanged(nameof(HasSkillSelection));
        OnPropertyChanged(nameof(CanRemoveConnector));
    }
}
