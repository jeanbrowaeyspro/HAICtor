using System.Globalization;
using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers;
using HAICtor.Core.Threading;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Chat;

/// <summary>
/// Ligne d'activité sous le fil d'un chat, tirée du .jsonl et des hooks (du fil de l'agent pour Mistral Vibe et Codex), jamais de l'écran du terminal : étape en
/// cours ("Commande Lister le projet"), sinon "L'agent travaille…", puis le temps écoulé depuis le début du travail vu
/// par HAICtor, les jetons de sortie du tour et les sous-agents en cours. Relue chaque seconde pendant le travail. Rien
/// quand une question ou une autorisation attend. La minuterie s'arrête par <see cref="Dispose"/>.
/// </summary>
/// <param name="activity">Dernière activité de la session ; null quand Claude Code ne tourne pas.</param>
/// <param name="turnRunning">Tour en cours d'un agent sans activité de session (Mistral Vibe, Codex), hors question ou autorisation.</param>
/// <param name="thread">Fil d'un agent sans activité de session, pour ses jetons du tour et ses tâches.</param>
/// <param name="step">Étape dont l'appel d'outil n'a pas encore de résultat ; null sans outil en cours.</param>
public sealed class ChatWorkLine(Func<SessionActivity?> activity, Func<ChatStepItem?> step, TimeProvider clock, Func<bool>? turnRunning = null,
    Func<AgentTranscript?>? thread = null)
    : ObservableObject, IDisposable
{
    /// <summary>Mise à jour du temps écoulé.</summary>
    private static readonly TimeSpan WorkTick = TimeSpan.FromSeconds(1);

    private bool _isWorking;
    private string? _message;
    private string? _details;
    private string? _taskText;

    /// <summary>Début du travail ; null tant que Claude ne travaille pas.</summary>
    private DateTimeOffset? _workingSince;
    private ITimer? _workTimer;

    /// <summary>L'agent travaille : la ligne d'activité s'affiche sous le fil, avec le bouton d'interruption.</summary>
    public bool IsWorking
    {
        get => _isWorking;
        private set => SetField(ref _isWorking, value);
    }

    /// <summary>Étape en cours, sinon "L'agent travaille…".</summary>
    public string? Message
    {
        get => _message;
        private set => SetField(ref _message, value);
    }

    /// <summary>Temps écoulé, jetons et sous-agents en cours ("12s · ↓ 1.2k jetons · 2 tâches en cours").</summary>
    public string? Details
    {
        get => _details;
        private set => SetField(ref _details, value);
    }

    /// <summary>Tâche en cours de la liste de Claude.</summary>
    public string? TaskText
    {
        get => _taskText;
        private set => SetField(ref _taskText, value);
    }

    /// <summary>Ligne relue d'après la dernière activité de la session.</summary>
    public void Update()
    {
        var now = clock.GetUtcNow();
        var current = activity();
        var working = current?.IsWorkingAt(now) ?? turnRunning?.Invoke() == true;
        _workingSince = working ? _workingSince ?? now : null;
        if (working && _workTimer is null)
            _workTimer = clock.CreateUiTimer(Update, WorkTick, WorkTick);
        else if (!working)
        {
            _workTimer?.Dispose();
            _workTimer = null;
        }
        var text = Localizer.Instance;
        Message = !working ? null : step() is { } running ? $"{text[running.Label]} {running.Text}".Trim() : text["The agent is working…"];
        var agent = thread?.Invoke();
        var tokens = current?.Transcript?.TurnOutputTokens ?? agent?.TurnOutputTokens ?? 0;
        var subagents = current?.RunningSubagents ?? 0;
        Details = !working ? null : string.Join(" · ", new[]
        {
            _workingSince is { } since ? FormatElapsed(now - since) : null,
            tokens > 0 ? text.Format("{0} tokens", "↓ " + FormatTokens(tokens)) : null,
            subagents > 0 ? text.Format(subagents == 1 ? "{0} task running" : "{0} tasks running", subagents) : null,
        }.OfType<string>());
        TaskText = !working ? null
            : (current?.Transcript?.Tasks ?? agent?.Tasks)?.FirstOrDefault(task => task.Status == TranscriptTaskStatus.InProgress) is { } task ? task.ActiveForm ?? task.Subject
            : null;
        IsWorking = working;
    }

    /// <summary>Temps écoulé écrit comme Claude Code : "12s", "1m 5s", "1h 2m 3s".</summary>
    public static string FormatElapsed(TimeSpan elapsed)
    {
        var seconds = Math.Max(0, (long)elapsed.TotalSeconds);
        var (hours, minutes, rest) = (seconds / 3600, seconds / 60 % 60, seconds % 60);
        return hours > 0 ? $"{hours}h {minutes}m {rest}s" : minutes > 0 ? $"{minutes}m {rest}s" : $"{rest}s";
    }

    /// <summary>Jetons écrits comme Claude Code : "900", "1.2k".</summary>
    public static string FormatTokens(long tokens) =>
        tokens < 1000 ? tokens.ToString(CultureInfo.InvariantCulture) : (tokens / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";

    public void Dispose() => _workTimer?.Dispose();
}
