using HAICtor.Core.Localization;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Accounts;

/// <summary>Connexion du compte Mistral de Mistral Vibe : état, connexion par le navigateur, déconnexion.</summary>
public interface IMistralAuth
{
    /// <summary>Mistral Vibe est installé.</summary>
    bool IsAvailable { get; }

    /// <summary>Compte connecté, null si l'état n'a pas pu être lu.</summary>
    Task<bool?> GetStatusAsync();

    /// <summary>Connexion dans le navigateur, rendue une fois finie ; arrêtée par <paramref name="cancellation"/>.</summary>
    Task ConnectAsync(CancellationToken cancellation);

    Task DisconnectAsync();
}

/// <summary>Partie Mistral de l'écran Connexions, affichée seulement si Mistral Vibe est installé.</summary>
public sealed class MistralAccountViewModel(IMistralAuth auth) : ObservableObject
{
    private bool? _connected;
    private bool _isBusy;
    private CancellationTokenSource? _login;
    private string _statusText = "";

    public bool IsAvailable => auth.IsAvailable;

    public bool IsConnected => _connected == true;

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
            StatusText = Localizer.Instance.Format("The connection of Mistral Vibe failed: {0}", failure);
    }

    public void CancelConnect() => _login?.Cancel();

    public async Task DisconnectAsync()
    {
        if (!CanDisconnect)
            return;
        var failure = await TryAsync(auth.DisconnectAsync);
        await CheckAsync();
        if (failure is not null && IsConnected)
            StatusText = Localizer.Instance.Format("The disconnection of Mistral Vibe failed: {0}", failure);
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
                                              or System.ComponentModel.Win32Exception or Providers.Acp.AcpException)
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
            true => Localizer.Instance["Mistral Vibe is connected to your Mistral account."],
            false => Localizer.Instance["Mistral Vibe is not connected to your Mistral account."],
            null => Localizer.Instance["The connection state of Mistral Vibe could not be read."],
        };
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
    }
}
