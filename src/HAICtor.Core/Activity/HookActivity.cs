using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;

namespace HAICtor.Core.Activity;

/// <summary>
/// État d'une session tiré de ses hooks : dernier état connu, son heure, demande d'autorisation en cours, et attente
/// due à une question posée à l'utilisateur (outil de question, notification d'attente) plutôt qu'à la fin du tour.
/// <see cref="ClearedTo"/> : identifiant de la session de Claude Code après le dernier /clear (nouveau fichier .jsonl).
/// </summary>
public sealed record HookSnapshot(SessionState? State, DateTimeOffset? StateAt, bool PermissionPending, bool Question = false,
    Guid? ClearedTo = null);

/// <summary>
/// Reconstitue l'état d'une session à partir des hooks reçus par HAICtor.Relay, dans l'ordre du fichier events.jsonl.
/// Une demande d'autorisation (PermissionRequest, ou à défaut la notification permission_prompt) reste en cours,
/// par agent, jusqu'au résultat de l'outil, au prochain outil du même agent, ou à la fin du tour.
/// </summary>
public sealed class HookActivity
{
    public const string SessionStart = "SessionStart";
    public const string UserPromptSubmit = "UserPromptSubmit";
    public const string PreToolUse = "PreToolUse";
    public const string PostToolUse = "PostToolUse";
    public const string PostToolUseFailure = "PostToolUseFailure";
    public const string PermissionRequest = "PermissionRequest";
    public const string Notification = "Notification";
    public const string Stop = "Stop";
    public const string StopFailure = "StopFailure";

    /// <summary>Hooks déclarés à Claude Code pour les sessions lancées par HAICtor.</summary>
    public static readonly IReadOnlyList<string> Events =
        [SessionStart, UserPromptSubmit, PreToolUse, PostToolUse, PostToolUseFailure, PermissionRequest, Notification, Stop, StopFailure];

    /// <summary>
    /// Notifications d'une question posée à l'utilisateur (hors autorisation). Le rappel d'inactivité (idle_prompt)
    /// n'en fait pas partie : il suit une fin de tour déjà connue par le hook Stop.
    /// </summary>
    private static readonly HashSet<string> WaitingNotifications =
        ["elicitation_dialog", "elicitation_url_dialog", "agent_needs_input"];

    /// <summary>Notifications sans effet sur l'état : rappel d'inactivité, connexion réussie.</summary>
    private static readonly HashSet<string> IgnoredNotifications = ["idle_prompt", "auth_success"];

    private const string PermissionNotification = "permission_prompt";
    private const string CompactSource = "compact";
    private const string ClearSource = "clear";

    private readonly List<(string? Agent, string? Tool)> _pending = [];
    // Dernier résultat de chaque outil de question, par agent : question répondue ailleurs (application Claude).
    private readonly Dictionary<(string? Agent, string Tool), DateTimeOffset> _questionsDone = [];
    // Dernière fin de tour ou relance de la session principale.
    private DateTimeOffset? _turnEnded;
    // Session principale arrêtée par la pause : les outils de la même réponse s'exécutent quand même (outil en cours,
    // outils lancés ensemble), et les sous-agents en arrière-plan sont arrêtés à leur prochain outil, sans relancer le
    // tour. Seul un nouveau message ou un redémarrage le relance.
    private bool _paused;
    private SessionState? _state;
    private DateTimeOffset? _stateAt;
    private bool _question;
    private Guid? _clearedTo;

    public HookSnapshot Snapshot() => new(_state, _stateAt, _pending.Count > 0, _question, _clearedTo);

    /// <summary>Repart de zéro (fichier vidé).</summary>
    public void Reset()
    {
        _pending.Clear();
        _questionsDone.Clear();
        _turnEnded = null;
        _paused = false;
        _state = null;
        _stateAt = null;
        _question = false;
        _clearedTo = null;
    }

    public void Apply(RelayEvent hook)
    {
        switch (hook.Event)
        {
            // Une question (choix, plan) passe aussi par le hook et la notification d'autorisation : elle reste une question.
            case PermissionRequest when !QuestionTools.Contains(hook.Tool):
                _pending.Add((hook.Agent, hook.Tool));
                return;
            case Notification when hook.Type == PermissionNotification:
                if (!_question && !_pending.Any(p => p.Agent == hook.Agent))
                    _pending.Add((hook.Agent, null));
                return;
            case Notification when hook.Type is { } type && WaitingNotifications.Contains(type):
                SetState(SessionState.WaitingForInput, hook.At, question: true);
                return;
            case Notification when hook.Type is not { } type || !IgnoredNotifications.Contains(type):
                FormatDrift.Shared.Report(FunctionFamily.Activity, "type de notification inconnu", hook.Type);
                return;
            case PreToolUse:
                _pending.RemoveAll(p => p.Agent == hook.Agent);
                if (_paused)
                    return;
                var asks = QuestionTools.Contains(hook.Tool);
                SetState(asks ? SessionState.WaitingForInput : SessionState.Running, hook.At, asks);
                return;
            case PostToolUse or PostToolUseFailure:
                var index = _pending.FindIndex(p => p.Agent == hook.Agent && (p.Tool is null || p.Tool == hook.Tool));
                if (index >= 0)
                    _pending.RemoveAt(index);
                if (QuestionTools.Contains(hook.Tool))
                    _questionsDone[(hook.Agent, hook.Tool!)] = hook.At;
                if (!_paused)
                    SetState(SessionState.Running, hook.At);
                return;
            // Fin d'un sous-agent remise comme un message pendant la pause : arrêtée aussitôt par le relais.
            case UserPromptSubmit when hook.IsNotification && _paused:
                return;
            case UserPromptSubmit:
                _pending.Clear();
                _paused = false;
                SetState(SessionState.Running, hook.At);
                return;
            case Stop or StopFailure:
            // Arrêt par la pause : le sous-agent arrêté rend la main à la session principale, arrêtée à son tour.
            case RelayPause.Event when hook.Agent is null:
                _pending.Clear();
                _turnEnded = hook.At;
                // Tour relancé par la fin d'un sous-agent en arrière-plan (sans UserPromptSubmit) : la pause tient toujours.
                _paused |= hook.Event == RelayPause.Event;
                SetState(SessionState.Finished, hook.At);
                return;
            case SessionStart:
                _pending.Clear();
                _turnEnded = hook.At;
                _paused = false;
                if (hook.Source != CompactSource)
                    SetState(SessionState.Idle, hook.At);
                if (hook.Source == ClearSource && Guid.TryParse(hook.Session, out var cleared))
                    _clearedTo = cleared;
                return;
        }
    }

    /// <summary>
    /// Demande déjà réglée sans HAICtor (réponse donnée dans l'application Claude, par Remote Control, ou dans le
    /// terminal) alors que son relais attend encore : résultat de l'outil de question reçu après elle, ou fin du tour
    /// de la session principale. Le résultat d'un outil ordinaire ne compte pas : deux appels du même outil peuvent
    /// tourner en parallèle.
    /// </summary>
    public bool Settled(RelayPermission request) =>
        (QuestionTools.Contains(request.Tool) && _questionsDone.TryGetValue((request.Agent, request.Tool), out var done) && done > request.At)
        || (request.Agent is null && _turnEnded > request.At);

    private void SetState(SessionState state, DateTimeOffset at, bool question = false)
    {
        _state = state;
        _stateAt = at;
        _question = question;
    }
}
