using HAICtor.Core.Model;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Supervision;

/// <summary>Nature de la réponse qu'une session attend.</summary>
public enum PendingKind
{
    Question,
    Permission,

    /// <summary>Question posée dans le terminal : HAICtor ne peut pas y répondre.</summary>
    Terminal,
}

/// <summary>Demande en attente dans une session. <paramref name="Id"/> change avec la demande : il est revérifié avant d'y répondre.</summary>
public sealed record PendingRequest(string Id, PendingKind Kind, string Title, string Detail);

/// <summary>Session vue par le superviseur vocal à un instant donné.</summary>
/// <param name="Since">Début de l'état actuel, null s'il n'est pas connu.</param>
/// <param name="Action">Action en cours.</param>
/// <param name="HasVoice">L'agent sait converser à voix haute dans sa session.</param>
public sealed record SupervisedSession(Guid Id, string Name, string Project, string Agent, SessionState State,
    DateTimeOffset? Since = null, string? Action = null, TurnSummary? Summary = null, PendingRequest? Pending = null,
    bool IsArchived = false, bool HasVoice = false);

/// <summary>Projet où ouvrir une session.</summary>
public sealed record SupervisedProject(string Name, string Folder);

/// <summary>Extrait retrouvé dans l'historique des conversations.</summary>
public sealed record SupervisorHit(Guid SessionId, string Session, string Project, DateTimeOffset At, string Excerpt);

/// <summary>Ce que le superviseur vocal lit de HAICtor et lui demande de faire. À appeler sur le fil de l'interface.</summary>
public interface ISupervisorHost
{
    /// <summary>Toutes les sessions, archivées comprises.</summary>
    IReadOnlyList<SupervisedSession> Sessions();

    IReadOnlyList<SupervisedProject> Projects();

    /// <summary>Fil de la session, lu hors du fil de l'interface.</summary>
    Task<IReadOnlyList<TranscriptEntry>> ReadAsync(Guid session);

    Task<IReadOnlyList<SupervisorHit>> SearchAsync(string text);

    /// <summary>Consommation par session et par modèle, et jauges des forfaits.</summary>
    Task<string> UsageAsync();

    /// <summary>Envoie un message, session relancée si elle est arrêtée. La saisie de la session n'est pas touchée.</summary>
    bool Send(Guid session, string text);

    /// <summary>Répond à la question <paramref name="requestId"/>. Faux si elle n'est plus en attente.</summary>
    bool Reply(Guid session, string requestId, string text);

    /// <summary>Écrit la consigne dans la saisie vide de la session. Faux si elle est occupée ou si la session ne tourne pas.</summary>
    bool Prepare(Guid session, string text);

    /// <summary>Ouvre une session ; lève <see cref="InvalidOperationException"/> si elle ne peut pas s'ouvrir.</summary>
    Guid Open(string folder, string title, string prompt, string model);

    /// <summary>Accepte une fois ou refuse l'autorisation <paramref name="requestId"/>. Faux si elle n'est plus en attente.</summary>
    bool AnswerPermission(Guid session, string requestId, bool allow);

    /// <summary>Affiche la session et ouvre sa conversation vocale.</summary>
    void Talk(Guid session);
}
