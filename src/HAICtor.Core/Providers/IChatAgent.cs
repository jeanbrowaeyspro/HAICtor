using HAICtor.Core.Chat;
using HAICtor.Core.Relay;

namespace HAICtor.Core.Providers;

/// <summary>
/// Agent sans terminal qui mène la conversation d'une session (Mistral Vibe, Codex) : ce que la session en affiche et lui
/// demande, quel que soit son protocole.
/// </summary>
public interface IChatAgent : IVoiceTranscriber, IDisposable
{
    /// <summary>Identifiant de la session chez l'agent, connu une fois ouverte.</summary>
    string? SessionId { get; }

    /// <summary>Tour en cours (message envoyé, réponse pas finie).</summary>
    bool IsRunning { get; }

    /// <summary>Demandes d'autorisation et questions qui attendent une réponse, au format des cartes du chat.</summary>
    IReadOnlyList<RelayPermission> Permissions { get; }

    /// <summary>Fil de la conversation converti en entrées du chat, avec jetons, titre et commandes.</summary>
    AgentTranscript Transcript { get; }

    /// <summary>Entrées prêtes dans <see cref="Transcript"/>, tour commencé ou fini, demande arrivée ou partie.</summary>
    event EventHandler? Changed;

    /// <summary>Arrête le tour : les demandes en attente sont annulées.</summary>
    Task CancelAsync();

    /// <summary>Réponse du chat à une demande d'autorisation ou à une question.</summary>
    void Answer(RelayPermission request, PermissionAnswer answer);
}
