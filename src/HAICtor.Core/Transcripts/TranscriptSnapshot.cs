using HAICtor.Core.Model;

namespace HAICtor.Core.Transcripts;

public enum SubagentState
{
    Running,
    Completed,
    Failed,

    /// <summary>Encore en cours dans le fichier d'une session qui ne tourne plus : arrêté avec elle.</summary>
    Stopped,
}

/// <summary>Sous-agent lancé par la session (outil Agent).</summary>
public sealed record SubagentInfo(
    string ToolUseId,
    string? AgentId,
    string Description,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    SubagentState State)
{
    /// <summary>Durée du sous-agent : jusqu'à sa fin, ou jusqu'à maintenant s'il tourne.</summary>
    public TimeSpan Elapsed(DateTimeOffset now) => (EndedAt ?? now) - StartedAt;
}

public enum TranscriptTaskStatus
{
    Pending,
    InProgress,
    Completed,
}

/// <summary>Tâche de la liste de travail de la session (TodoWrite ou TaskCreate / TaskUpdate).</summary>
public sealed record TranscriptTask(string Id, string Subject, string? ActiveForm, TranscriptTaskStatus Status);

/// <summary>État d'une session lu dans son fichier .jsonl.</summary>
public sealed record TranscriptSnapshot(
    SessionState State,
    string? Model,
    long? ContextTokens,
    long ContextWindow,
    IReadOnlyList<SubagentInfo> Subagents,
    IReadOnlyList<TranscriptTask> Tasks)
{
    /// <summary>Remplissage du contexte en %, null tant qu'aucune réponse n'a donné sa consommation.</summary>
    public double? ContextPercent => ContextTokens is { } tokens ? 100.0 * tokens / ContextWindow : null;

    /// <summary>Dernier mode de permission écrit par Claude Code (permissionMode : default, acceptEdits, plan, auto...).</summary>
    public string? PermissionMode { get; init; }

    /// <summary>Heure de la ligne qui a donné <see cref="PermissionMode"/>.</summary>
    public DateTimeOffset? PermissionModeAt { get; init; }

    /// <summary>Heure de la ligne qui a donné <see cref="State"/>, null tant qu'aucune ligne ne l'a fixé.</summary>
    public DateTimeOffset? StateAt { get; init; }

    /// <summary>La dernière réponse est une erreur de connexion de Claude Code (connexion absente ou expirée).</summary>
    public bool LoginRequired { get; init; }

    /// <summary>Titre de la session (<see cref="TranscriptTitle"/>), null tant qu'elle n'en a pas.</summary>
    public string? Title { get; init; }

    /// <summary>Heures de lancement des commandes en arrière-plan pas encore finies.</summary>
    public IReadOnlyList<DateTimeOffset> BackgroundCommandsStartedAt { get; init; } = [];

    /// <summary>
    /// Jetons de sortie du tour en cours, depuis le dernier message de l'utilisateur : chaque réponse compte une fois
    /// écrite dans le fichier (le total avance par paliers, pas pendant l'écriture d'une réponse).
    /// </summary>
    public long TurnOutputTokens { get; init; }

    /// <summary>
    /// Un sous-agent ou une commande lancés en arrière-plan depuis <paramref name="since"/> tournent encore. Ceux
    /// d'un lancement précédent de la session sont écartés : leur fin n'a jamais été écrite.
    /// </summary>
    public bool HasBackgroundWorkSince(DateTimeOffset? since) =>
        Subagents.Any(s => s.State == SubagentState.Running && IsSince(s.StartedAt, since))
        || BackgroundCommandsStartedAt.Any(at => IsSince(at, since));

    /// <summary>
    /// État d'une session qui ne tourne plus : ses sous-agents encore en cours dans le fichier sont arrêtés, à
    /// l'heure de la dernière ligne qui a fixé l'état (à leur lancement si elle est plus ancienne).
    /// </summary>
    public TranscriptSnapshot Ended() => this with
    {
        Subagents = [.. Subagents.Select(s => s.State == SubagentState.Running
            ? s with { State = SubagentState.Stopped, EndedAt = StateAt > s.StartedAt ? StateAt : s.StartedAt }
            : s)],
    };

    /// <summary>Heure qui n'est pas antérieure à <paramref name="since"/> (vrai quand l'une des deux est inconnue).</summary>
    public static bool IsSince(DateTimeOffset? at, DateTimeOffset? since) => !(at < since);
}
