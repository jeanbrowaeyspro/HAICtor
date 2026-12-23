using System.Collections.ObjectModel;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;
using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Providers.Common.Plugins;

/// <summary>Liste de plugins affichée : celle par défaut (<paramref name="Key"/> null) ou celle d'un projet.</summary>
public sealed record PluginScope(string Name, string? Key)
{
    public override string ToString() => Name;
}

/// <summary>Plugin installé et sa case Actif dans la liste affichée.</summary>
public sealed class PluginChoiceRow(SourcePlugin plugin, bool isActive, bool canRemove, Action<PluginChoiceRow, bool> setActive) : ObservableObject
{
    private bool _isActive = isActive;

    public string Name => plugin.Name;

    public string Source => plugin.Source;

    public string Description => plugin.Description;

    /// <summary>Plugin d'un dépôt de tiers, installé un par un.</summary>
    public bool CanRemove => canRemove;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetField(ref _isActive, value))
                setActive(this, value);
        }
    }
}

/// <summary>Plugin d'un dépôt connu, à installer.</summary>
public sealed record AvailablePlugin(string Source, string Name)
{
    public override string ToString() => $"{Name} ({Source})";
}

/// <summary>
/// Plugins et mémoire de la source commune dans les Paramètres, et leur publication automatique : une modification faite
/// par un agent part après un moment de calme. Les méthodes s'appellent depuis le fil de l'interface.
/// </summary>
public sealed class CommonPluginsViewModel : ObservableObject, IDisposable
{
    /// <summary>Un agent corrige un skill en plusieurs écritures : la publication attend qu'il ait fini.</summary>
    private static readonly TimeSpan PublishDelay = TimeSpan.FromMinutes(3);

    private readonly CommonPlugins _plugins;
    private readonly CommonMemory _memory;
    private readonly CommonSource _source;
    private readonly IDialogs _dialogs;
    private readonly Func<IEnumerable<(string Name, string Folder)>> _projects;
    private readonly Action _changed;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private FolderWatcher? _pluginsWatcher;
    private FolderWatcher? _choicesWatcher;
    private PluginScope _scope = new("", null);
    private AvailablePlugin? _selectedAvailable;
    private string _statusText = "";
    private bool _isBusy;

    /// <param name="projects">Projets de HAICtor : nom affiché et dossier.</param>
    /// <param name="changed">Plugins ou mémoire changés par l'utilisateur : sessions en cours et synchronisation suivent.</param>
    public CommonPluginsViewModel(CommonPlugins plugins, CommonMemory memory, CommonSource source, IDialogs dialogs,
        Func<IEnumerable<(string Name, string Folder)>> projects, Action changed)
    {
        _plugins = plugins;
        _memory = memory;
        _source = source;
        _dialogs = dialogs;
        _projects = projects;
        _changed = changed;
    }

    public bool IsEnabled => _plugins.IsEnabled;

    public bool CanEnable => !IsEnabled;

    public bool HasMemory => _plugins.HasMemory;

    public bool CanShareMemory => !HasMemory;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
                OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !_isBusy;

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    /// <summary>Dépôts, avec le problème de leur dernière mise à jour.</summary>
    public ObservableCollection<string> Sources { get; } = [];

    public ObservableCollection<PluginChoiceRow> Rows { get; } = [];

    public ObservableCollection<PluginScope> Scopes { get; } = [];

    public ObservableCollection<AvailablePlugin> Available { get; } = [];

    public bool HasAvailable => Available.Count > 0;

    public AvailablePlugin? SelectedAvailable
    {
        get => _selectedAvailable;
        set => SetField(ref _selectedAvailable, value);
    }

    public PluginScope Scope
    {
        get => _scope;
        set
        {
            // Null pendant que la liste des projets est refaite.
            if (value is not null && SetField(ref _scope, value))
                ShowRows();
        }
    }

    /// <summary>Le projet affiché a sa propre liste : il peut revenir à celle par défaut.</summary>
    public bool HasOwnList => IsEnabled && _scope.Key is { } key && _plugins.Choices.Projects.ContainsKey(key);

    /// <summary>Au démarrage de HAICtor : modifications en attente publiées, dépôts mis à jour, puis surveillés.</summary>
    public async Task StartAsync()
    {
        if (!IsEnabled)
            return;
        Watch();
        await SyncAsync();
    }

    private void Watch()
    {
        _pluginsWatcher?.Dispose();
        _choicesWatcher?.Dispose();
        _pluginsWatcher = _choicesWatcher = null;
        if (!IsEnabled)
            return;
        _pluginsWatcher = FolderWatcher.TryCreate(_source.PluginsDirectory, PublishDelay, _context, () => SyncAsync().Forget(),
            path => !Path.GetRelativePath(_source.PluginsDirectory, path).Split('\\').Any(part => part.StartsWith(".git", StringComparison.Ordinal)
                || part.StartsWith(".external", StringComparison.Ordinal) || part.EndsWith(".partial", StringComparison.Ordinal)));
        // Choix reçus d'un autre poste par la synchronisation.
        _choicesWatcher = FolderWatcher.TryCreate(_source.Directory, TimeSpan.FromSeconds(1), _context, () =>
        {
            if (_plugins.HasReceivedChoices())
                SyncAsync().Forget();
        }, path => path.Equals(_source.ChoicesFile, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Relit les plugins et les choix.</summary>
    public void Reload()
    {
        Guard(() =>
        {
            Sources.Clear();
            Available.Clear();
            var selected = _scope.Key;
            Scopes.Clear();
            Scopes.Add(new PluginScope(Localizer.Instance["Default list"], null));
            if (IsEnabled)
            {
                foreach (var source in _plugins.Choices.Sources)
                    Sources.Add(source.Repository + (_plugins.ReportOf(source)?.Problem is { } problem ? " : " + problem : ""));
                foreach (var (source, plugin) in _plugins.Available().OrderBy(item => item.Plugin.Name, StringComparer.OrdinalIgnoreCase))
                    Available.Add(new AvailablePlugin(source.Name, plugin.Name));
                foreach (var project in _projects().Where(project => project.Folder.Length > 0)
                             .Select(project => new PluginScope(project.Name, _source.Portable(project.Folder)))
                             .DistinctBy(scope => scope.Key, StringComparer.OrdinalIgnoreCase)
                             .OrderBy(scope => scope.Name, StringComparer.OrdinalIgnoreCase))
                    Scopes.Add(project);
            }
            _scope = Scopes.FirstOrDefault(scope => scope.Key == selected) ?? Scopes[0];
        });
        ShowRows();
        foreach (var name in new[] { nameof(IsEnabled), nameof(CanEnable), nameof(HasMemory), nameof(CanShareMemory), nameof(HasAvailable), nameof(Scope) })
            OnPropertyChanged(name);
    }

    private void ShowRows()
    {
        Guard(() =>
        {
            Rows.Clear();
            if (IsEnabled)
                foreach (var plugin in _plugins.Installed().OrderBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase))
                    Rows.Add(new PluginChoiceRow(plugin, _plugins.Choices.IsActive(plugin.Name, _scope.Key),
                        !_plugins.Choices.Sources.Find(source => source.Name == plugin.Source)!.All,
                        (row, active) => RunAsync(() => _plugins.SetActiveAsync(row.Name, _scope.Key, active), "", notify: true).Forget()));
        });
        OnPropertyChanged(nameof(HasOwnList));
    }

    public async Task EnableAsync()
    {
        if (Confirm("Share the plugins between the agents? HAICtor clones their repositories in the .haictor folder, links them in each agent and turns off the copies installed in Claude Code. A plugin corrected by an agent is then published automatically, if your account can publish to its repository. On each other computer, activate the plugins too: until then, they are missing there."))
            await RunAsync(() => _plugins.EnableAsync(), "Plugins shared between the agents.", notify: true);
    }

    public async Task DisableAsync()
    {
        if (Confirm("Give the plugins back to Claude Code? The links are removed from each agent. The repositories stay in the .haictor folder."))
            await RunAsync(NothingAfter(_plugins.DisableAsync), "Plugins given back to Claude Code.", notify: true);
    }

    /// <summary>La source commune est désactivée : ses plugins et sa mémoire ne sont plus donnés à personne. Rend la réussite.</summary>
    internal async Task<bool> WithdrawAsync()
    {
        if (IsEnabled && !await RunAsync(NothingAfter(_plugins.DisableAsync), "", notify: true))
            return false;
        return !HasMemory || await RunAsync(NothingAfter(() => _plugins.SetMemoryAsync(false)), "", notify: false);
    }

    /// <summary>Publie les modifications et récupère celles des dépôts.</summary>
    public Task SyncAsync() => RunAsync(() => _plugins.SyncAsync(), "Plugins up to date.", notify: false);

    public Task UseDefaultListAsync() => _scope.Key is { } key
        ? RunAsync(() => _plugins.ChangeAsync(choices => choices.Projects.Remove(key)), "", notify: true)
        : Task.CompletedTask;

    public async Task AddSourceAsync()
    {
        if (_dialogs.AskText(Localizer.Instance["Add a plugin repository"], Localizer.Instance["GitHub repository (owner/name):"], "") is not { } text)
            return;
        var repository = text.Trim().TrimEnd('/');
        if (repository.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            repository = repository["https://github.com/".Length..];
        if (repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            repository = repository[..^4];
        if (repository.Split('/') is not [var owner, var name] || !PluginMarketplace.IsFolderName(owner) || !PluginMarketplace.IsFolderName(name))
        {
            StatusText = Localizer.Instance["GitHub repository (owner/name):"] + " ?";
            return;
        }
        await RunAsync(() => _plugins.AddSourceAsync(repository), "Repository added.", notify: true);
    }

    public Task InstallAsync() => SelectedAvailable is { } plugin
        ? RunAsync(() => _plugins.InstallAsync(plugin.Source, plugin.Name, true), "", notify: true)
        : Task.CompletedTask;

    public Task RemoveAsync(PluginChoiceRow row) =>
        RunAsync(() => _plugins.InstallAsync(row.Source, row.Name, false), "", notify: true);

    public async Task ShareMemoryAsync()
    {
        var existing = _memory.Existing();
        var list = existing.Count == 0 ? Localizer.Instance["none"]
            : string.Join(", ", existing.Select(memory => $"{memory.Name} ({memory.Files})"));
        if (!_dialogs.Confirm(Localizer.Instance["Common source of the agents"], Localizer.Instance.Format(
                "Share one memory between the agents? The memories of Claude Code are copied to the .haictor folder, one section per project: {0}. The originals are not modified. The common memory is synchronized between your computers.", list)))
            return;
        await RunAsync(NothingAfter(async () =>
        {
            await Task.Run(() => _memory.Import(existing));
            await _plugins.SetMemoryAsync(true);
        }), "Memory shared between the agents.", notify: true);
    }

    public async Task UnshareMemoryAsync()
    {
        if (Confirm("Give each agent its own memory back? The common memory stays in the .haictor folder."))
            await RunAsync(NothingAfter(() => _plugins.SetMemoryAsync(false)), "Each agent uses its own memory again.", notify: true);
    }

    private bool Confirm(string message) => _dialogs.Confirm(Localizer.Instance["Common source of the agents"], Localizer.Instance[message]);

    private static Func<Task<IReadOnlyList<string>>> NothingAfter(Func<Task> operation) => async () =>
    {
        await operation();
        return [];
    };

    /// <summary>Exécute une opération, puis montre ses problèmes ou <paramref name="done"/>. Rend vrai si elle n'a pas échoué.</summary>
    private async Task<bool> RunAsync(Func<Task<IReadOnlyList<string>>> operation, string done, bool notify)
    {
        IsBusy = true;
        var enabled = IsEnabled;
        var succeeded = false;
        string status;
        try
        {
            var problems = await operation();
            status = problems.Count > 0 ? string.Join(Environment.NewLine, problems) : done.Length > 0 ? Localizer.Instance[done] : "";
            succeeded = true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            Log.Warning("Plugins de la source commune : opération en échec", exception);
            status = Localizer.Instance.Format("The operation failed: {0}", exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
        if (enabled != IsEnabled)
            Watch();
        Reload();
        StatusText = status;
        if (succeeded && notify)
            _changed();
        return succeeded;
    }

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = Localizer.Instance.Format("The operation failed: {0}", exception.Message);
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is CommonSourceException or IOException or UnauthorizedAccessException or InvalidOperationException;

    public void Dispose()
    {
        _pluginsWatcher?.Dispose();
        _choicesWatcher?.Dispose();
    }
}
