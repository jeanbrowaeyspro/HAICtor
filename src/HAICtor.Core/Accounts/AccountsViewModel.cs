using HAICtor.Core.Localization;
using HAICtor.Core.Sync;
using HAICtor.Core.Threading;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Accounts;

/// <summary>
/// Écran Connexions : état de la connexion de Claude Code, de Mistral Vibe et de GitHub CLI, connexion de Claude Code
/// par son abonnement. La partie GitHub reprend le modèle de l'onglet Synchronisation.
/// </summary>
public sealed class AccountsViewModel : ObservableObject, IDisposable
{
    private readonly IClaudeAuth _claude;
    private readonly SynchronizationContext? _context;
    private CancellationTokenSource? _login;
    private ClaudeStatus? _claudeStatus;
    private bool _isBusy;
    private string? _loginUrl;
    private string _claudeStatusText = "";

    /// <param name="sync">Synchronisation des réglages, qui porte la connexion GitHub ; null sans GitHub.</param>
    /// <param name="mistral">Compte Mistral de Mistral Vibe ; null sans partie Mistral.</param>
    public AccountsViewModel(IClaudeAuth claude, ConfigSyncViewModel? sync, IMistralAuth? mistral = null)
    {
        _claude = claude;
        Sync = sync;
        Mistral = mistral is { IsAvailable: true } ? new MistralAccountViewModel(mistral) : null;
        _context = SynchronizationContext.Current;
        UpdateClaudeStatus();
        if (sync is not null)
            sync.PropertyChanged += OnSyncChanged;
    }

    /// <summary>Se détache de la synchronisation, qui vit plus longtemps que cet écran.</summary>
    public void Dispose()
    {
        if (Sync is not null)
            Sync.PropertyChanged -= OnSyncChanged;
    }

    private void OnSyncChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConfigSyncViewModel.IsConnected))
            OnPropertyChanged(nameof(NeedsGitHub));
    }

    public ConfigSyncViewModel? Sync { get; }

    /// <summary>Partie Mistral, null si Mistral Vibe n'est pas installé.</summary>
    public MistralAccountViewModel? Mistral { get; }

    /// <summary>Claude Code est installé mais pas connecté (connexion absente ou expirée).</summary>
    public bool NeedsClaude => _claude.IsAvailable && _claudeStatus?.LoggedIn == false;

    /// <summary>GitHub CLI est installé mais pas connecté.</summary>
    public bool NeedsGitHub => Sync is { IsGitHubCliAvailable: true, IsConnected: false };

    public bool IsClaudeAvailable => _claude.IsAvailable;

    public bool IsClaudeConnected => _claudeStatus?.LoggedIn == true;

    public bool CanConnectClaude => _claude.IsAvailable && !_isBusy && !IsClaudeConnected;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value))
                return;
            OnPropertyChanged(nameof(CanConnectClaude));
            OnPropertyChanged(nameof(IsWaitingForClaude));
        }
    }

    /// <summary>Connexion en cours dans le navigateur.</summary>
    public bool IsWaitingForClaude => _isBusy && _login is not null;

    /// <summary>Page de connexion donnée par Claude Code, pour l'ouvrir si le navigateur ne s'est pas ouvert seul.</summary>
    public string? LoginUrl
    {
        get => _loginUrl;
        private set
        {
            if (SetField(ref _loginUrl, value))
                OnPropertyChanged(nameof(HasLoginUrl));
        }
    }

    public bool HasLoginUrl => _loginUrl is not null;

    public string ClaudeStatusText
    {
        get => _claudeStatusText;
        private set => SetField(ref _claudeStatusText, value);
    }

    /// <summary>Lit l'état des deux connexions ; vrai si l'une manque.</summary>
    public async Task<bool> CheckAsync()
    {
        await CheckClaudeAsync();
        if (Sync is not null)
            await Sync.AccountChecked;
        OnPropertyChanged(nameof(NeedsGitHub));
        return NeedsClaude || NeedsGitHub;
    }

    /// <summary>Lit l'état de la connexion de Claude Code ; état inconnu si la lecture échoue.</summary>
    public async Task CheckClaudeAsync()
    {
        ClaudeStatus? status = null;
        if (_claude.IsAvailable)
        {
            ClaudeStatusText = Localizer.Instance["Checking..."];
            try
            {
                status = await _claude.GetStatusAsync();
            }
            catch (Exception exception) when (exception is ClaudeAuthException or IOException or InvalidOperationException
                                                  or System.ComponentModel.Win32Exception)
            {
                status = null;
            }
        }
        SetClaudeStatus(status);
    }

    /// <summary>Lance la connexion de Claude Code dans le navigateur ; vrai une fois connecté.</summary>
    public async Task<bool> ConnectClaudeAsync()
    {
        if (!CanConnectClaude)
            return false;
        _login = new CancellationTokenSource();
        IsBusy = true;
        ClaudeStatusText = Localizer.Instance["Waiting for the sign-in in your browser..."];
        var failure = (string?)null;
        try
        {
            await _claude.LoginAsync(url => _context.Post(() => LoginUrl = url), _login.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is ClaudeAuthException or IOException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            failure = exception.Message;
        }
        finally
        {
            _login.Dispose();
            _login = null;
            LoginUrl = null;
            IsBusy = false;
        }
        await CheckClaudeAsync();
        if (failure is not null && !IsClaudeConnected)
            ClaudeStatusText = Localizer.Instance.Format("The connection of Claude Code failed: {0}", failure);
        return IsClaudeConnected;
    }

    public void CancelClaudeConnect() => _login?.Cancel();

    private void SetClaudeStatus(ClaudeStatus? status)
    {
        _claudeStatus = status;
        UpdateClaudeStatus();
        OnPropertyChanged(nameof(NeedsClaude));
        OnPropertyChanged(nameof(IsClaudeConnected));
        OnPropertyChanged(nameof(CanConnectClaude));
    }

    private void UpdateClaudeStatus() =>
        ClaudeStatusText = !_claude.IsAvailable ? Localizer.Instance["Claude Code is not installed."]
            : _claudeStatus?.LoggedIn switch
            {
                true when _claudeStatus.Email is not null => Localizer.Instance.Format("Claude Code is connected to the account {0}.",
                    _claudeStatus.Plan is null ? _claudeStatus.Email : $"{_claudeStatus.Email} ({_claudeStatus.Plan})"),
                true => Localizer.Instance["Claude Code is connected to your account."],
                false => Localizer.Instance["Claude Code is not connected to your account, or the connection has expired."],
                null => Localizer.Instance["The connection state of Claude Code could not be read."],
            };
}

