using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Activity;

/// <summary>
/// Activité d'une session lancée par HAICtor : hooks et barre d'état (relais), fichier .jsonl de Claude Code, et ce que
/// HAICtor sait lui-même (lancement, message en attente ou envoyé, dernière fois que l'utilisateur l'a vue).
/// </summary>
public sealed record SessionActivity(HookSnapshot? Hooks = null, TranscriptSnapshot? Transcript = null, StatusLineData? Status = null)
{
    /// <summary>Délai au-delà duquel un message envoyé sans suite (commande sans trace) ne compte plus comme du travail.</summary>
    public static readonly TimeSpan PromptAcknowledgeDelay = TimeSpan.FromSeconds(10);

    /// <summary>Lancement du processus : les lignes du .jsonl plus anciennes (reprise) ne disent rien de son état.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Claude Code démarre avec un message qui lui sera envoyé dès qu'il acceptera la saisie.</summary>
    public bool Starting { get; init; }

    /// <summary>Dernier message envoyé à Claude Code par HAICtor.</summary>
    public DateTimeOffset? PromptSentAt { get; init; }

    /// <summary>Dernière fois que l'utilisateur avait la session sous les yeux.</summary>
    public DateTimeOffset? SeenAt { get; init; }

    /// <summary>Session marquée non vue (Session.Unread) : une session inactive compte comme réponse finie.</summary>
    public bool Unread { get; init; }

    /// <summary>Dernier écran lu dans le terminal de Claude Code, null avant la première lecture.</summary>
    public TerminalScreen? Screen { get; init; }

    /// <summary>Saisie de Claude Code visible sans interruption depuis cette heure ; null tant qu'elle est cachée.</summary>
    public DateTimeOffset? InputBoxSince { get; init; }

    /// <summary>Nouvel écran lu à <paramref name="now"/> : la saisie qui réapparaît date de maintenant.</summary>
    public SessionActivity WithScreen(TerminalScreen screen, DateTimeOffset now) => this with
    {
        Screen = screen,
        InputBoxSince = !screen.InputBox ? null : Screen?.InputBox == true ? InputBoxSince : now,
    };

    /// <summary>
    /// Question des hooks refermée sans hook (Échap sur le choix : ni résultat d'outil ni fin de tour) : la saisie
    /// de Claude Code, cachée pendant la question, est revenue depuis.
    /// </summary>
    private bool QuestionClosed => Hooks is { Question: true, StateAt: { } askedAt } && InputBoxSince > askedAt;

    /// <summary>
    /// Claude Code attend une réponse qui ne se donne que dans son terminal : menu ou écran du premier lancement, ou
    /// question des hooks encore ouverte.
    /// </summary>
    public bool AsksInTerminal => Screen?.Menu == true || Screen?.Setup == true || (Hooks?.Question == true && !QuestionClosed);

    /// <summary>
    /// Suggestion de réponse de Claude Code, seulement à la fin d'un tour (hook Stop) sans message envoyé depuis :
    /// avant, sa saisie vide peut montrer d'autres textes atténués.
    /// </summary>
    public string? Suggestion =>
        Hooks is { State: SessionState.Finished, StateAt: { } finishedAt } && !(PromptSentAt > finishedAt) ? Screen?.Suggestion : null;

    /// <summary>L'agent travaille à l'heure donnée : session en cours (<see cref="StateAt"/>) sans question posée dans le terminal.</summary>
    public bool IsWorkingAt(DateTimeOffset now) => StateAt(now) == SessionState.Running && !AsksInTerminal;

    /// <summary>
    /// Heure du dernier échange : message envoyé, ou dernier état daté des hooks ou du .jsonl, sauf l'état inactif
    /// (démarrage, commande locale) qui ne dit pas que Claude ou l'utilisateur ont fait quelque chose.
    /// </summary>
    public DateTimeOffset? LastExchangeAt => new[]
    {
        PromptSentAt,
        Hooks is { State: not (null or SessionState.Idle) } ? Hooks.StateAt : null,
        Transcript is { State: not SessionState.Idle } ? Transcript.StateAt : null,
    }.Max();

    /// <summary>État de la session maintenant.</summary>
    public SessionState State => StateAt(DateTimeOffset.Now);

    /// <summary>
    /// État de la session à l'heure donnée. En attente tant qu'une autorisation est demandée, qu'un menu attend un
    /// choix dans le terminal ou qu'un écran du premier lancement attend une réponse, même au démarrage (confiance du
    /// dossier, avant tout hook) ; en cours pendant le
    /// démarrage avec un message à envoyer ; sinon la plus récente des sources datées (hooks, .jsonl depuis le
    /// lancement, message envoyé depuis moins de <see cref="PromptAcknowledgeDelay"/>), inactive si aucune ne l'est
    /// encore. Une question refermée sans hook compte comme une fin de tour au retour de la saisie. Une réponse finie
    /// ou une session inactive restent en cours tant que du travail de fond tourne ; une réponse finie et vue depuis
    /// devient inactive, sauf si la session est marquée non vue (<see cref="Unread"/>).
    /// </summary>
    public SessionState StateAt(DateTimeOffset now)
    {
        if (Hooks?.PermissionPending == true || Screen is { Menu: true } or { Setup: true })
            return SessionState.WaitingForInput;
        if (Starting)
            return SessionState.Running;
        DatedState? latest = null;
        if (QuestionClosed)
            latest = new DatedState(SessionState.Finished, InputBoxSince!.Value);
        else if (Hooks is { State: { } hookState, StateAt: { } hookAt })
            latest = new DatedState(hookState, hookAt);
        if (Transcript is { StateAt: { } lineAt } && TranscriptSnapshot.IsSince(lineAt, StartedAt))
            latest = Latest(latest, new DatedState(Transcript.State, lineAt));
        if (PromptSentAt is { } sentAt && now - sentAt < PromptAcknowledgeDelay)
            latest = Latest(latest, new DatedState(SessionState.Running, sentAt));
        var state = latest?.State ?? SessionState.Idle;
        if (state is SessionState.Finished or SessionState.Idle && Transcript?.HasBackgroundWorkSince(StartedAt) == true)
            return SessionState.Running;
        if (Unread && state == SessionState.Idle)
            return SessionState.Finished;
        if (!Unread && state == SessionState.Finished && SeenAt >= latest!.At)
            return SessionState.Idle;
        return state;
    }

    /// <summary>
    /// Ce que la session attend de l'utilisateur quand elle est en attente ou a fini : une autorisation, la réponse
    /// à une question ou un choix dans le terminal, sinon sa réponse après la fin du tour.
    /// </summary>
    public WaitReason WaitReason =>
        Hooks?.PermissionPending == true ? WaitReason.Permission
        : AsksInTerminal ? WaitReason.Question
        : WaitReason.Finished;

    /// <summary>Sous-agents en cours lancés depuis le démarrage de la session.</summary>
    public int RunningSubagents =>
        Transcript?.Subagents.Count(s => s.State == SubagentState.Running && TranscriptSnapshot.IsSince(s.StartedAt, StartedAt)) ?? 0;

    /// <summary>Fenêtres de compactage automatique de Claude Code (réglage autoCompactWindow, générale et par modèle).</summary>
    public AutoCompactWindows AutoCompactWindows { get; init; } = AutoCompactWindows.None;

    /// <summary>
    /// Fenêtre de compactage du modèle en cours (celui de la barre d'état, sinon du .jsonl), null si elle n'est pas
    /// fixée : plus petite que la fenêtre du modèle, c'est elle que le contexte remplit avant le compactage.
    /// </summary>
    public long? AutoCompactWindow => AutoCompactWindows.For(Status?.ModelId ?? Transcript?.Model);

    /// <summary>Remplissage du contexte : celui de la barre d'état (<see cref="StatusContextPercent"/>), sinon celui du .jsonl.</summary>
    public double? ContextPercent =>
        StatusContextPercent ?? (Transcript is { ContextTokens: { } tokens } transcript ? Percent(tokens, transcript.ContextWindow) : null);

    /// <summary>
    /// Remplissage du contexte d'après la barre d'état : ses jetons rapportés à la fenêtre du modèle, ou à la fenêtre
    /// de compactage si elle est plus petite ; à défaut le pourcentage calculé par Claude Code.
    /// </summary>
    public double? StatusContextPercent =>
        Status is { ContextTokens: { } tokens, ContextWindowSize: { } window } ? Percent(tokens, window) : Status?.ContextPercent;

    private double Percent(long tokens, long modelWindow) =>
        100.0 * tokens / (AutoCompactWindow is { } compact && compact < modelWindow ? compact : modelWindow);

    private static DatedState Latest(DatedState? current, DatedState candidate) =>
        current is null || candidate.At > current.At ? candidate : current;

    private sealed record DatedState(SessionState State, DateTimeOffset At);
}
