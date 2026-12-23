using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Providers.Codex;

namespace HAICtor.Core.Supervision;

/// <summary>Outil proposé au modèle : nom, usage et paramètres (schéma JSON).</summary>
public sealed record SupervisorTool(string Name, string Description, JsonObject Parameters);

/// <summary>Appel d'un outil par le modèle.</summary>
public sealed record SupervisorCall(string Id, string Tool, JsonElement Arguments);

/// <summary>Résultat rendu au modèle.</summary>
public sealed record SupervisorAnswer(bool Success, string Text);

/// <summary>Ce qu'il faut pour ouvrir la conversation.</summary>
/// <param name="Instructions">Consignes du modèle qui traite les demandes et de la voix.</param>
/// <param name="Context">État des sessions au départ.</param>
/// <param name="Model">Modèle qui traite les demandes, vide pour celui de Codex.</param>
/// <param name="VoiceModel">Modèle de la voix, vide pour celui de Codex.</param>
public sealed record SupervisorStart(string Instructions, string Context, IReadOnlyList<SupervisorTool> Tools, string Model, string VoiceModel);

/// <summary>
/// Conversation vocale du superviseur chez un fournisseur, une instance par conversation. Les évènements peuvent arriver
/// sur un fil quelconque.
/// </summary>
public interface ISupervisorVoice : IDisposable
{
    /// <summary>Quelqu'un parle : vrai pour l'utilisateur, faux pour le superviseur.</summary>
    event Action<bool>? Speaking;

    /// <summary>Phrase finie : vrai pour l'utilisateur, faux pour le superviseur, puis son texte.</summary>
    event Action<bool, string>? Said;

    /// <summary>Conversation terminée d'elle-même, avec l'erreur s'il y en a une.</summary>
    event Action<string?>? Ended;

    /// <summary>L'abonnement a atteint sa limite.</summary>
    event Action? LimitReached;

    /// <summary>Jauges du forfait envoyées pendant la conversation (seulement ce qui a changé).</summary>
    event Action<CodexPlanUsage>? PlanUsageChanged;

    /// <summary>Exécution d'un outil demandé par le modèle.</summary>
    Func<SupervisorCall, Task<SupervisorAnswer>>? Execute { get; set; }

    /// <summary>Ouvre la conversation ; rend la main quand on peut parler.</summary>
    Task StartAsync(SupervisorStart start);

    /// <summary>Fait dire un texte au superviseur.</summary>
    Task SayAsync(string text);

    /// <summary>Joue ou coupe la voix du superviseur, micro inchangé.</summary>
    void PlaySound(bool on);

    Task StopAsync();
}
