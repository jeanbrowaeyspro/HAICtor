using HAICtor.Chat;
using HAICtor.Core.Chat;
using HAICtor.Core.Diff;
using HAICtor.Core.Memory;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Sessions;

namespace HAICtor.Sessions;

/// <summary>
/// Session qui tourne, quel que soit son agent (Claude Code dans un terminal, Mistral Vibe par ACP) : ce que la zone
/// centrale, la barre de session et les onglets de droite en affichent.
/// </summary>
internal interface IRunningSession : IDisposable
{
    Session Session { get; }

    ChatViewModel Chat { get; }

    SessionView View { get; }

    SessionControls Controls { get; }

    DiffViewModel Changes { get; }

    MemoryViewModel Memory { get; }

    Core.Preview.FilesViewModel Files { get; }

    CommandShell Shell { get; }

    /// <summary>Session inactive sans interruption depuis cette heure (mise en veille) ; null tant qu'elle ne l'est pas.</summary>
    DateTimeOffset? IdleSince { get; set; }

    /// <summary>Ce que la session demande à l'utilisateur quand elle l'attend.</summary>
    WaitReason WaitReason { get; }

    /// <summary>Mémoire vive de tous les processus de la session, terminal de commandes compris.</summary>
    long MemoryBytes { get; }

    /// <summary>Identifiants de tous les processus de la session, terminal de commandes compris.</summary>
    IReadOnlyList<int> ProcessIds { get; }
}
