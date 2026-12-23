using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Accounts;

/// <summary>Connexion du compte d'un agent autre que Claude Code : état, connexion par le navigateur, déconnexion.</summary>
public interface IAgentAuth
{
    SessionProvider Provider { get; }

    /// <summary>Nom de l'agent, ex. "Mistral Vibe".</summary>
    string AgentName { get; }

    /// <summary>Nom du compte, ex. "Mistral".</summary>
    string AccountName { get; }

    /// <summary>L'agent est installé.</summary>
    bool IsAvailable { get; }

    /// <summary>Compte connecté, null si l'état n'a pas pu être lu.</summary>
    Task<bool?> GetStatusAsync();

    /// <summary>Connexion dans le navigateur, rendue une fois finie ; arrêtée par <paramref name="cancellation"/>.</summary>
    Task ConnectAsync(CancellationToken cancellation);

    Task DisconnectAsync();
}

/// <summary>Compte d'un agent dans l'écran Connexions, affiché seulement si l'agent est installé.</summary>
public sealed class AgentAccountViewModel(IAgentAuth auth) : ObservableObject
{
    private bool? _connected;
    private bool _isBusy;
    private CancellationTokenSource? _login;
    private string _statusText = "";

    public SessionProvider Provider => auth.Provider;

    public string Title => Localizer.Instance.Format("{0} account", auth.AccountName);

    public bool IsConnected => _connected == true;

    /// <summary>État du compte, null s'il n'est pas connu.</summary>
    public bool? Connected => _connected;

    public bool CanConnect => auth.IsAvailable && !_isBusy && _connected == false;

    public bool CanDisconnect => !_isBusy && IsConnected;

    /// <summary>Connexion en cours dans le navigateur.</summary>
    public bool IsWaiting => _isBusy && _login is not null;

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    /// <summary>Lit l'état du compte ; état inconnu si la lecture échoue.</summary>
    public async Task CheckAsync()
    {
        if (!auth.IsAvailable)
            return;
        StatusText = Localizer.Instance["Checking..."];
        bool? connected = null;
        await TryAsync(async () => connected = await auth.GetStatusAsync());
        SetConnected(connected);
    }

    /// <summary>Connexion dans le navigateur, puis relecture de l'état.</summary>
    public async Task ConnectAsync()
    {
        if (!CanConnect)
            return;
        _login = new CancellationTokenSource();
        StatusText = Localizer.Instance["Waiting for the sign-in in your browser..."];
        string? failure;
        try
        {
            failure = await TryAsync(() => auth.ConnectAsync(_login.Token));
        }
        finally
        {
            _login.Dispose();
            _login = null;
            OnPropertyChanged(nameof(IsWaiting));
        }
        await CheckAsync();
        if (failure is not null && !IsConnected)
            StatusText = Localizer.Instance.Format("The connection of {0} failed: {1}", auth.AgentName, failure);
    }

    public void CancelConnect() => _login?.Cancel();

    public async Task DisconnectAsync()
    {
        if (!CanDisconnect)
            return;
        var failure = await TryAsync(auth.DisconnectAsync);
        await CheckAsync();
        if (failure is not null && IsConnected)
            StatusText = Localizer.Instance.Format("The disconnection of {0} failed: {1}", auth.AgentName, failure);
    }

    /// <summary>Opération sur le compte, boutons grisés pendant ce temps ; rend le message d'échec, null si réussie ou annulée.</summary>
    private async Task<string?> TryAsync(Func<Task> action)
    {
        SetBusy(true);
        try
        {
            await action();
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception or Providers.Rpc.RpcException)
        {
            return exception.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
        OnPropertyChanged(nameof(IsWaiting));
    }

    private void SetConnected(bool? connected)
    {
        _connected = connected;
        StatusText = connected switch
        {
            true => Localizer.Instance.Format("{0} is connected to your {1} account.", auth.AgentName, auth.AccountName),
            false => Localizer.Instance.Format("{0} is not connected to your {1} account.", auth.AgentName, auth.AccountName),
            null => Localizer.Instance.Format("The connection state of {0} could not be read.", auth.AgentName),
        };
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
    }
}
