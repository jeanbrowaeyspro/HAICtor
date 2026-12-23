using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Vibe;

namespace HAICtor.Sessions;

/// <summary>Sessions Mistral Vibe : forfait et réglages propres à Vibe (le commun est dans SessionManager.Agents.cs).</summary>
internal sealed partial class SessionManager
{
    /// <summary>Sessions Mistral dont vibe-acp tourne.</summary>
    public IReadOnlyList<VibeSession> Vibe => _agents.Values.OfType<VibeSession>().ToList();

    /// <summary>Forfait Mistral Vibe.</summary>
    public PlanUsage<VibePlanUsage> MistralPlan { get; } = new("Forfait Mistral");

    /// <summary>
    /// Forfait relu par un vibe-acp lancé pour l'occasion tant qu'aucune session Mistral ne le relit elle-même : la jauge est
    /// à jour dès le démarrage, et après une connexion faite dans les Paramètres.
    /// </summary>
    public BackgroundReading MistralReading => _mistralReading ??= new BackgroundReading("Forfait Mistral", TimeSpan.FromMinutes(15),
        Dispatcher, () => VibeAcp() is not null && Vibe.Count == 0, async () =>
        {
            var usage = await Accounts.VibeAuth.GetPlanUsageAsync();
            if (Vibe.Count == 0)
                MistralPlan.Set(usage);
        });

    private BackgroundReading? _mistralReading;

    /// <summary>Chemin de vibe-acp, null si Mistral Vibe n'est pas installé ; remplaçable pour les tests.</summary>
    internal Func<string?> VibeAcp { get; init; } = () => ExternalTools.Shared.VibeAcp;

    private VibeSession CreateVibe(AgentSessionSetup setup)
    {
        var vibe = new VibeSession(setup) { Suggests = MistralSuggestion };
        vibe.PlanUsageChanged += (_, usage) =>
        {
            MistralPlan.Set(usage);
            // Relu à l'ouverture et après chaque tour : les jetons du tour sont à indexer.
            ResponseFinished?.Invoke(this, EventArgs.Empty);
        };
        return vibe;
    }
}
