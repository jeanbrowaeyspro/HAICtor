using System.Collections.ObjectModel;
using System.Globalization;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Sync;

/// <summary>
/// Onglet Synchronisation des Paramètres : connexion à GitHub par GitHub CLI (code affiché, saisi sur GitHub), choix ou
/// création du dépôt privé, synchronisation au démarrage, après chaque modification (une fois le calme revenu) et à la
/// demande. Les méthodes s'appellent depuis le fil de l'interface.
/// </summary>
public sealed class ConfigSyncViewModel : ObservableObject, IDisposable
{
    public const string DefaultRepositoryName = "claude-config";

    private readonly IGitHubCli _cli;
    private readonly ConfigSynchronizer _synchronizer;
    private readonly string _syncDirectory;
    private readonly string _configDirectory;
    private readonly string? _sourceDirectory;
    private readonly Action? _refreshSource;
    private readonly string? _settingsFile;
    private readonly string? _workspaceFile;
    private readonly string? _remindersFile;
    private readonly TimeSpan _watchDelay;
    private readonly SynchronizationContext? _context;
    private readonly SyncState _state;
    private ConfigWatcher? _watcher;
    private CancellationTokenSource? _login;
    private string? _account;
    private bool _isBusy;
    private bool _changedWhileBusy;
    private string _statusText = "";
    private string? _deviceCode;
    private string? _selectedRepository;
    private string _newRepositoryName = DefaultRepositoryName;
    private string? _backupText;
    private SyncReport? _lastReport;

    /// <param name="createRepository">Clone de travail, à qui l'on passe le compte connecté.</param>
    /// <param name="settingsFile">Fichier de réglages de HAICtor surveillé, null pour ne pas le surveiller.</param>
    /// <param name="sourceDirectory">Dossier de la source commune des agents, null pour ne pas la synchroniser.</param>
    /// <param name="refreshSource">Remet à jour les renvois des agents vers la source, avant et après chaque synchronisation (fil de travail).</param>
    public ConfigSyncViewModel(IGitHubCli cli, Func<Func<string?>, ISyncRepository> createRepository, string configDirectory,
        string syncDirectory, Func<byte[]>? exportSettings, Func<byte[], bool>? importSettings, string? settingsFile,
        TimeSpan? watchDelay = null, Func<DateTime>? clock = null,
        Func<byte[]>? exportWorkspace = null, Func<byte[], bool>? importWorkspace = null, string? workspaceFile = null,
        Func<byte[]>? exportReminders = null, Func<byte[], bool>? importReminders = null, string? remindersFile = null,
        string? sourceDirectory = null, Action? refreshSource = null)
    {
        _cli = cli;
        _workspaceFile = workspaceFile;
        _remindersFile = remindersFile;
        _configDirectory = configDirectory;
        _sourceDirectory = sourceDirectory;
        _refreshSource = refreshSource;
        _syncDirectory = syncDirectory;
        _settingsFile = settingsFile;
        _watchDelay = watchDelay ?? TimeSpan.FromSeconds(5);
        _context = SynchronizationContext.Current;
        _state = SyncState.Load(syncDirectory);
        _synchronizer = new ConfigSynchronizer(createRepository(() => _account), configDirectory, syncDirectory, exportSettings,
            importSettings, clock, exportWorkspace, importWorkspace, exportReminders, importReminders, sourceDirectory);
        foreach (var conflict in _state.Conflicts)
            Conflicts.Add(conflict);
        Conflicts.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasConflicts));
        ExcludedFiles.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasExcludedFiles));
        UpdateStatus();
    }

    /// <summary>Le bouton de connexion est proposé : GitHub CLI installé, pas de compte connecté ni de connexion en cours.</summary>
    public bool CanConnect => _cli.IsAvailable && _account is null && _deviceCode is null;

    /// <summary>Connecté avec un dépôt choisi : la synchronisation est possible.</summary>
    public bool HasRepository => IsConnected && _state.Repository is not null;

    public bool HasConflicts => Conflicts.Count > 0;

    public bool HasExcludedFiles => ExcludedFiles.Count > 0;

    public bool IsGitHubCliAvailable => _cli.IsAvailable;

    public string? Account
    {
        get => _account;
        private set
        {
            if (!SetField(ref _account, value))
                return;
            OnPropertyChanged(nameof(IsConnected));
            OnPropertyChanged(nameof(AccountText));
            OnPropertyChanged(nameof(CanConnect));
            OnPropertyChanged(nameof(HasRepository));
            UpdateWatcher();
        }
    }

    public bool IsConnected => _account is not null;

    public string AccountText => _account is null
        ? Localizer.Instance["Not connected to GitHub."]
        : Localizer.Instance.Format("Connected to GitHub as {0}.", _account);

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

    /// <summary>Code à saisir sur github.com/login/device pendant la connexion.</summary>
    public string? DeviceCode
    {
        get => _deviceCode;
        private set
        {
            if (!SetField(ref _deviceCode, value))
                return;
            OnPropertyChanged(nameof(IsWaitingForCode));
            OnPropertyChanged(nameof(CanConnect));
        }
    }

    public bool IsWaitingForCode => _deviceCode is not null;

    public string DeviceUrl => GitHubCli.DeviceUrl;

    /// <summary>Dépôt choisi "propriétaire/nom".</summary>
    public string? Repository => _state.Repository;

    public string RepositoryText => _state.Repository is null
        ? Localizer.Instance["No repository chosen yet."]
        : Localizer.Instance.Format("Repository: {0}", _state.Repository);

    public ObservableCollection<string> Repositories { get; } = [];

    public string? SelectedRepository
    {
        get => _selectedRepository;
        set => SetField(ref _selectedRepository, value);
    }

    public string NewRepositoryName
    {
        get => _newRepositoryName;
        set => SetField(ref _newRepositoryName, value);
    }

    public bool IsEnabled
    {
        get => _state.Enabled;
        set
        {
            if (_state.Enabled == value)
                return;
            _state.Enabled = value;
            SaveState();
            OnPropertyChanged();
            UpdateWatcher();
        }
    }

    public string LastSyncText => _state.LastSync is { } last
        ? Localizer.Instance.Format("Last synchronization: {0}", last.ToString("g", CultureInfo.CurrentCulture))
        : Localizer.Instance["Never synchronized."];

    /// <summary>Fichiers modifiés des deux côtés : rien n'a été écrasé.</summary>
    public ObservableCollection<string> Conflicts { get; } = [];

    /// <summary>Fichiers non envoyés car ils contiennent un jeton ou une clé.</summary>
    public ObservableCollection<string> ExcludedFiles { get; } = [];

    /// <summary>Dossier où ont été sauvegardés les fichiers locaux remplacés lors de la dernière synchronisation.</summary>
    public string? BackupText
    {
        get => _backupText;
        private set => SetField(ref _backupText, value);
    }

    /// <summary>Au démarrage de HAICtor : état de la connexion, puis synchronisation si tout est prêt.</summary>
    public async Task StartAsync()
    {
        if (!_cli.IsAvailable)
        {
            _accountChecked.TrySetResult();
            return;
        }
        await RunAsync(async () => Account = await _cli.AccountAsync());
        _accountChecked.TrySetResult();
        UpdateStatus();
        if (CanSynchronize)
            await SyncNowAsync();
    }

    private readonly TaskCompletionSource _accountChecked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Terminée quand <see cref="StartAsync"/> connaît le compte connecté, avant la synchronisation.</summary>
    public Task AccountChecked => _accountChecked.Task;

    private bool CanSynchronize => IsConnected && _state.Repository is not null && _state.Enabled;

    public async Task ConnectAsync()
    {
        if (_isBusy)
            return;
        _login = new CancellationTokenSource();
        bool connected;
        try
        {
            connected = await RunAsync(async () =>
            {
                StatusText = Localizer.Instance["Waiting for the GitHub code..."];
                Account = await _cli.LoginAsync(code => _context.Post(() =>
                {
                    DeviceCode = code;
                    StatusText = Localizer.Instance["Enter this code on GitHub, then authorize GitHub CLI."];
                }), _login.Token);
            });
        }
        finally
        {
            DeviceCode = null;
            _login.Dispose();
            _login = null;
        }
        if (!connected)
            return;
        UpdateStatus();
        await LoadRepositoriesAsync();
    }

    public void CancelConnect() => _login?.Cancel();

    public async Task DisconnectAsync()
    {
        if (_account is not { } account)
            return;
        if (!await RunAsync(() => _cli.LogoutAsync(account)))
            return;
        Account = null;
        Repositories.Clear();
        UpdateStatus();
    }

    public async Task LoadRepositoriesAsync() =>
        await RunAsync(async () =>
        {
            var repositories = await _cli.PrivateRepositoriesAsync();
            Repositories.Clear();
            foreach (var repository in repositories)
                Repositories.Add(repository);
            SelectedRepository = _state.Repository is { } current && Repositories.Contains(current, StringComparer.OrdinalIgnoreCase)
                ? current
                : Repositories.FirstOrDefault(r => r.EndsWith("/" + DefaultRepositoryName, StringComparison.OrdinalIgnoreCase))
                  ?? Repositories.FirstOrDefault();
        });

    /// <summary>
    /// Synchronise avec ce dépôt. Changer de dépôt repart de zéro : la configuration du dépôt est récupérée, ce qu'elle
    /// remplace est d'abord sauvegardé, et ce qui n'existe qu'en local y est envoyé.
    /// </summary>
    public async Task UseRepositoryAsync(string repository)
    {
        if (!string.Equals(_state.Repository, repository, StringComparison.OrdinalIgnoreCase))
        {
            _state.Repository = repository;
            _state.Base.Clear();
            _state.Conflicts.Clear();
            _state.LastSync = null;
            Conflicts.Clear();
            SaveState();
            OnPropertyChanged(nameof(Repository));
            OnPropertyChanged(nameof(RepositoryText));
            OnPropertyChanged(nameof(HasRepository));
            OnPropertyChanged(nameof(LastSyncText));
        }
        UpdateWatcher();
        await SyncNowAsync();
    }

    public async Task CreateRepositoryAsync()
    {
        var name = NewRepositoryName.Trim();
        if (name.Length == 0)
            return;
        string? created = null;
        await RunAsync(async () => created = await _cli.CreatePrivateRepositoryAsync(name));
        if (created is null)
            return;
        if (!Repositories.Contains(created, StringComparer.OrdinalIgnoreCase))
            Repositories.Add(created);
        SelectedRepository = created;
        await UseRepositoryAsync(created);
    }

    /// <summary>
    /// Règle les conflits : la version locale ou celle du dépôt l'emporte, puis synchronise. Rien pendant une autre
    /// opération (l'état de synchronisation est alors en cours de modification) ; fichiers lus hors du fil de l'interface.
    /// </summary>
    public async Task ResolveConflictsAsync(bool keepLocal)
    {
        if (_isBusy)
            return;
        var resolved = await RunAsync(async () =>
        {
            await Task.Run(() => _synchronizer.ResolveConflicts(_state, keepLocal));
            Conflicts.Clear();
            SaveState();
        });
        if (resolved)
            await SyncNowAsync();
    }

    public async Task SyncNowAsync()
    {
        if (_isBusy)
        {
            _changedWhileBusy = true;
            return;
        }
        if (!IsConnected || _state.Repository is null)
            return;
        SyncReport? report = null;
        await RunAsync(async () =>
        {
            StatusText = Localizer.Instance["Synchronizing..."];
            report = await Task.Run(async () =>
            {
                _refreshSource?.Invoke();
                var result = await _synchronizer.RunAsync(_state);
                _refreshSource?.Invoke();
                return result;
            });
            SaveState();
        });
        if (report is not null)
            Show(report);
        if (_changedWhileBusy)
        {
            _changedWhileBusy = false;
            await AutoSyncAsync();
        }
    }

    /// <summary>Après une modification surveillée : synchronise seulement si un fichier synchronisé a vraiment changé.</summary>
    public async Task AutoSyncAsync()
    {
        if (!CanSynchronize)
            return;
        if (_isBusy)
        {
            _changedWhileBusy = true;
            return;
        }
        bool changed;
        try
        {
            changed = await Task.Run(() => _synchronizer.HasLocalChanges(_state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fichier en cours d'écriture : la synchronisation complète tranchera.
            changed = true;
        }
        if (changed)
            await SyncNowAsync();
    }

    private void Show(SyncReport report)
    {
        _lastReport = report;
        Conflicts.Clear();
        foreach (var conflict in report.Conflicts)
            Conflicts.Add(conflict);
        foreach (var file in report.ExcludedSecrets.Where(f => !ExcludedFiles.Contains(f)))
            ExcludedFiles.Add(file);
        if (report.BackupDirectory is not null)
            BackupText = Localizer.Instance.Format("Replaced files were saved in {0}", report.BackupDirectory);
        OnPropertyChanged(nameof(LastSyncText));
        StatusText = report.Succeeded
            ? report.Conflicts.Count > 0
                ? Localizer.Instance["Synchronized, except files modified on both sides."]
                : Localizer.Instance["Synchronized."]
            : Localizer.Instance.Format("Synchronization failed: {0}", report.Error ?? "");
    }

    /// <summary>Exécute une opération en signalant l'activité ; une erreur s'affiche dans l'état. Rend vrai si elle a réussi.</summary>
    private async Task<bool> RunAsync(Func<Task> operation)
    {
        IsBusy = true;
        try
        {
            await operation();
            return true;
        }
        catch (OperationCanceledException)
        {
            UpdateStatus();
            return false;
        }
        catch (Exception ex) when (ex is GitHubCliException or IOException or UnauthorizedAccessException)
        {
            StatusText = Localizer.Instance.Format("The operation failed: {0}", ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateStatus()
    {
        StatusText = !_cli.IsAvailable
            ? Localizer.Instance["GitHub CLI is not installed: install it from the prerequisites."]
            : !IsConnected
                ? Localizer.Instance["Connect to GitHub to synchronize the settings of Claude Code between your computers."]
                : _state.Repository is null
                    ? Localizer.Instance["Choose or create the private repository that stores your settings."]
                    : "";
    }

    private void UpdateWatcher()
    {
        if (CanSynchronize && _watcher is null)
            _watcher = new ConfigWatcher(_configDirectory, _settingsFile, _watchDelay, () => _context.Post(() => AutoSyncAsync().Forget()), _workspaceFile, _remindersFile, _sourceDirectory);
        else if (!CanSynchronize && _watcher is not null)
        {
            _watcher.Dispose();
            _watcher = null;
        }
    }


    /// <summary>Source commune activée ou désactivée : son dossier, peut-être tout juste créé, est surveillé, puis synchronisé.</summary>
    public async Task SourceChangedAsync()
    {
        _watcher?.Dispose();
        _watcher = null;
        UpdateWatcher();
        await AutoSyncAsync();
    }

    /// <summary>
    /// Une synchronisation demandée par la commande de pilotage, même si la synchronisation automatique est décochée :
    /// compte relu s'il n'est pas connu, fin d'une opération en cours attendue. Rend la réussite et le bilan en texte.
    /// </summary>
    public async Task<(bool Succeeded, string Message)> SyncOnceAsync()
    {
        while (_isBusy)
            await Task.Delay(100);
        if (_account is null && _cli.IsAvailable && !await RunAsync(async () => Account = await _cli.AccountAsync()))
            return (false, StatusText);
        if (!HasRepository)
        {
            UpdateStatus();
            return (false, StatusText);
        }
        var previous = _lastReport;
        await SyncNowAsync();
        var report = _lastReport;
        if (report is null || ReferenceEquals(report, previous))
            return (false, StatusText);
        var lines = new List<string> { StatusText };
        lines.AddRange(report.Conflicts.Select(key => "- " + key));
        if (report.ExcludedSecrets.Count > 0)
        {
            lines.Add(Localizer.Instance["Not synchronized, a key or a token was found:"]);
            lines.AddRange(report.ExcludedSecrets.Select(key => "- " + key));
        }
        return (report.Succeeded && report.Conflicts.Count == 0, string.Join(Environment.NewLine, lines));
    }

    private void SaveState()
    {
        try
        {
            _state.Save(_syncDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = Localizer.Instance.Format("Synchronization failed: {0}", ex.Message);
        }
    }

    public void Dispose()
    {
        _login?.Cancel();
        _watcher?.Dispose();
        _watcher = null;
    }
}
