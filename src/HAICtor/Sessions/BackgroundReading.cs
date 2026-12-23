using System.Windows.Threading;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Providers.Rpc;

namespace HAICtor.Sessions;

/// <summary>
/// Lecture faite chez un agent par un programme lancé pour l'occasion : au démarrage, à intervalle régulier et sur demande,
/// une seule à la fois. Un échec (hors ligne, agent en panne) est seulement journalisé.
/// </summary>
/// <param name="label">Ce qui est lu, pour le journal.</param>
/// <param name="canRead">Faux si l'agent n'est pas installé ou si une de ses sessions donne déjà ces informations.</param>
internal sealed class BackgroundReading(string label, TimeSpan interval, Dispatcher dispatcher, Func<bool> canRead, Func<Task> read)
{
    private DispatcherTimer? _timer;
    private bool _reading;

    /// <summary>Première lecture tout de suite, puis à chaque intervalle.</summary>
    public void Start()
    {
        if (_timer is not null)
            return;
        _timer = new DispatcherTimer(interval, DispatcherPriority.Background, (_, _) => RefreshAsync().Forget(), dispatcher);
        _timer.Start();
        RefreshAsync().Forget();
    }

    public void Stop() => _timer?.Stop();

    public async Task RefreshAsync()
    {
        if (_reading || !canRead())
            return;
        _reading = true;
        try
        {
            await read();
        }
        catch (Exception exception) when (IsAgentFailure(exception))
        {
            Log.Info($"{label} : lecture en échec ({exception.Message})");
        }
        finally
        {
            _reading = false;
        }
    }

    /// <summary>Agent injoignable, en panne ou qui refuse la demande.</summary>
    public static bool IsAgentFailure(Exception exception) =>
        exception is RpcException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception;
}

/// <summary>Dernières jauges connues du forfait d'un agent.</summary>
/// <param name="label">Nom du forfait, pour le journal.</param>
internal sealed class PlanUsage<T>(string label) where T : class
{
    /// <summary>Null tant que le forfait n'est pas connu, ou compte déconnecté.</summary>
    public T? Current { get; private set; }

    public event EventHandler? Changed;

    /// <summary>
    /// Forfait relu. Une lecture sans résultat (réponse non reconnue, compte vu non connecté) garde la dernière valeur :
    /// seule la déconnexion du compte (<see cref="Clear"/>) masque la jauge.
    /// </summary>
    public void Set(T? usage)
    {
        if (usage is null)
        {
            Log.Info($"{label} non lu (réponse non reconnue ou compte vu non connecté) : dernière valeur gardée");
            return;
        }
        Current = usage;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Compte déconnecté : jauges masquées.</summary>
    public void Clear()
    {
        Current = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
