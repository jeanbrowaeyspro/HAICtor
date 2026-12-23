using HAICtor.Core.Diagnostics;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Vibe;

namespace HAICtor.Sessions;

/// <summary>Sessions Mistral Vibe : forfait et réglages propres à Vibe (le commun est dans SessionManager.Agents.cs).</summary>
internal sealed partial class SessionManager
{
    /// <summary>Sessions Mistral dont vibe-acp tourne.</summary>
    public IReadOnlyList<VibeSession> Vibe => _agents.Values.OfType<VibeSession>().ToList();

    /// <summary>Dernier quota du forfait Mistral Vibe lu, null tant qu'il n'est pas connu.</summary>
    public VibePlanUsage? MistralPlanUsage { get; private set; }

    /// <summary>Le quota du forfait Mistral Vibe a été relu.</summary>
    public event EventHandler? MistralPlanUsageChanged;

    /// <summary>Relecture du forfait sans session Mistral ouverte.</summary>
    private static readonly TimeSpan MistralPlanInterval = TimeSpan.FromMinutes(15);

    private System.Windows.Threading.DispatcherTimer? _mistralPlanTimer;
    private bool _readingMistralPlan;

    /// <summary>
    /// Jauge du forfait Mistral tenue à jour dès le démarrage, sans attendre une session Mistral : lue tout de suite, puis
    /// toutes les <see cref="MistralPlanInterval"/> tant qu'aucune session Mistral ne la relit elle-même.
    /// </summary>
    public void WatchMistralPlan()
    {
        if (_mistralPlanTimer is not null)
            return;
        _mistralPlanTimer = new System.Windows.Threading.DispatcherTimer(MistralPlanInterval,
            System.Windows.Threading.DispatcherPriority.Background, (_, _) => RefreshMistralPlanAsync().Forget(), Dispatcher);
        _mistralPlanTimer.Start();
        RefreshMistralPlanAsync().Forget();
    }

    /// <summary>
    /// Forfait relu par un vibe-acp lancé pour l'occasion (compte connecté ou déconnecté depuis les Paramètres compris) ;
    /// rien si Vibe n'est pas installé ou si une session Mistral tourne.
    /// </summary>
    public async Task RefreshMistralPlanAsync()
    {
        if (ExternalTools.Shared.VibeAcp is null || Vibe.Count > 0 || _readingMistralPlan)
            return;
        _readingMistralPlan = true;
        try
        {
            var usage = await Accounts.VibeAuth.GetPlanUsageAsync();
            if (Vibe.Count > 0)
                return;
            SetMistralPlan(usage);
        }
        catch (Exception exception) when (exception is Core.Providers.Rpc.RpcException or IOException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            // Hors ligne ou Vibe en échec : dernière jauge gardée.
            Log.Info($"Forfait Mistral non lu ({exception.Message})");
        }
        finally
        {
            _readingMistralPlan = false;
        }
    }

    /// <summary>
    /// Quota relu. Une lecture sans résultat (réponse de /usage non reconnue, compte vu non connecté) garde la dernière
    /// valeur : seule la déconnexion du compte (<see cref="ClearMistralPlan"/>) masque la jauge.
    /// </summary>
    private void SetMistralPlan(VibePlanUsage? usage)
    {
        if (usage is null)
        {
            Log.Info("Forfait Mistral non lu (réponse de /usage non reconnue ou compte vu non connecté) : dernière valeur gardée");
            return;
        }
        MistralPlanUsage = usage;
        MistralPlanUsageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Compte Mistral déconnecté : jauge du forfait masquée.</summary>
    public void ClearMistralPlan()
    {
        MistralPlanUsage = null;
        MistralPlanUsageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Chemin de vibe-acp, null si Mistral Vibe n'est pas installé ; remplaçable pour les tests.</summary>
    internal Func<string?> VibeAcp { get; init; } = () => ExternalTools.Shared.VibeAcp;

    private VibeSession CreateVibe(AgentSessionSetup setup)
    {
        var vibe = new VibeSession(setup) { Suggests = MistralSuggestion };
        vibe.PlanUsageChanged += (_, usage) =>
        {
            SetMistralPlan(usage);
            // Relu à l'ouverture et après chaque tour : les jetons du tour sont à indexer.
            ResponseFinished?.Invoke(this, EventArgs.Empty);
        };
        return vibe;
    }
}
