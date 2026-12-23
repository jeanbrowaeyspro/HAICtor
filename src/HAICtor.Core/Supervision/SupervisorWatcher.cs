using HAICtor.Core.Localization;
using HAICtor.Core.Model;

namespace HAICtor.Core.Supervision;

/// <summary>Appel d'outil fini d'une session, pour repérer les blocages et les conflits.</summary>
/// <param name="Target">Commande ou fichier visé.</param>
/// <param name="WrittenFile">Chemin complet du fichier écrit, null si l'outil n'écrit pas.</param>
/// <param name="Error">Début du message d'erreur, null si l'outil a réussi.</param>
public sealed record SupervisedStep(string Id, DateTimeOffset At, string Tool, string Target, string? WrittenFile, string? Error);

/// <summary>
/// Surveillance locale des sessions, sans modèle : changements d'état notés au journal, suivis demandés, même erreur
/// répétée, même fichier écrit par deux sessions. À appeler sur le fil de l'interface.
/// </summary>
public sealed class SupervisorWatcher(ISupervisorHost host, SupervisorMemory memory, Func<SupervisorActionLevel> level,
    Func<SupervisorInterruptLevel> interrupt, TimeProvider clock)
{
    /// <summary>Échecs identiques de suite qui font un blocage probable.</summary>
    public const int RepeatedErrors = 3;

    /// <summary>Deux écritures du même fichier par deux sessions dans ce délai : conflit possible.</summary>
    public static readonly TimeSpan ConflictWindow = TimeSpan.FromMinutes(30);

    private readonly Dictionary<Guid, (SessionState State, string? RequestId)> _known = [];
    private readonly Dictionary<string, (Guid Session, DateTimeOffset At)> _writes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _signalled = [];
    private readonly DateTimeOffset _startedAt = clock.GetUtcNow();

    /// <summary>Phrase à dire à l'utilisateur ; jamais levé en mode silence.</summary>
    public event Action<string>? Notice;

    /// <summary>Suivis ou mode silence modifiés.</summary>
    public event Action? Changed;

    public void Add(SupervisorWatch watch)
    {
        memory.Add(watch);
        Changed?.Invoke();
    }

    public void Cancel(SupervisorWatch watch)
    {
        if (memory.Remove(watch))
            Changed?.Invoke();
    }

    /// <summary>Suspend ou reprend les annonces ; le bilan suivant part du début du silence.</summary>
    public void SetSilent(bool silent)
    {
        if (memory.IsSilent == silent)
            return;
        memory.IsSilent = silent;
        if (silent)
            memory.ReportedAt = clock.GetUtcNow();
        Changed?.Invoke();
    }

    /// <summary>
    /// État relu d'une session. Le premier état connu ne déclenche rien, ni une réponse déjà vue. Les attentes et les fins de
    /// tour sont dites par l'annonce vocale existante : ici, elles sont seulement notées.
    /// </summary>
    public void Update(SupervisedSession session)
    {
        var known = _known.TryGetValue(session.Id, out var previous);
        _known[session.Id] = (session.State, session.Pending?.Id);
        if (!known)
            return;
        if (session.State == SessionState.WaitingForInput
            && (previous.State != SessionState.WaitingForInput || (session.Pending is { } request && previous.RequestId != request.Id)))
        {
            var text = Localizer.Instance.Format("{0} is waiting for you: {1}", session.Name,
                session.Pending?.Title is { Length: > 0 } title ? title : Localizer.Instance["question"]);
            Note(session, text, session.Pending?.Id);
            // Session suivie : son attente est dite même quand le niveau d'interruption la garde pour le bilan.
            if (interrupt() == SupervisorInterruptLevel.OnRequest && memory.Watches.Any(watch => watch.SessionId == session.Id))
                Say(text);
        }
        if (previous.State is not (SessionState.Running or SessionState.WaitingForInput)
            || session.State is not (SessionState.Finished or SessionState.Idle or SessionState.Ended))
            return;
        Note(session, session.State == SessionState.Ended ? Localizer.Instance.Format("{0} was stopped.", session.Name)
            : Localizer.Instance.Format("{0} has finished.", session.Name));
        foreach (var watch in memory.Watches.Where(watch => watch.SessionId == session.Id).ToList())
            Complete(watch, session);
    }

    /// <summary>
    /// Suivi arrivé à terme. La suite ne part d'elle-même que sans condition de réussite, au niveau "Transmettre" au moins, vers
    /// une session qui n'attend rien, et si le tour n'a pas été arrêté.
    /// </summary>
    private void Complete(SupervisorWatch watch, SupervisedSession session)
    {
        var text = Localizer.Instance;
        memory.Remove(watch);
        Changed?.Invoke();
        var ended = session.State == SessionState.Ended ? text.Format("{0} was stopped.", watch.Session) : text.Format("{0} has finished.", watch.Session);
        if (watch is not { ThenSessionId: { } target, ThenSession: { } targetName, ThenText: { } next })
        {
            Say(ended);
            return;
        }
        var ready = host.Sessions().FirstOrDefault(other => other.Id == target) is { Pending: null, IsArchived: false };
        var sent = !watch.OnlyIfSuccessful && session.State != SessionState.Ended && level() >= SupervisorActionLevel.Transmit && ready
            && host.Send(target, next);
        if (sent)
            memory.Add(new SupervisorEntry(clock.GetUtcNow(), SupervisorEntryKind.Action, text.Format("Sent to {0}: {1}", targetName, next), target));
        var outcome = text.Format(sent ? "The next instruction was sent to {0}." : "The next instruction for {0} is waiting for your agreement: {1}",
            targetName, next);
        Note(session, ended + " " + outcome);
        Say(ended + " " + outcome);
    }

    /// <summary>Derniers appels d'outils finis d'une session, du plus ancien au plus récent ; ceux d'avant le démarrage ne comptent pas.</summary>
    public void Inspect(SupervisedSession session, IReadOnlyList<SupervisedStep> steps)
    {
        steps = [.. steps.Where(step => step.At >= _startedAt)];
        if (steps.TakeLast(RepeatedErrors).ToList() is { Count: RepeatedErrors } last && last[0].Error is { } error
            && last.All(step => step.Error == error && step.Tool == last[0].Tool)
            && _signalled.Add($"{session.Id}|{last[0].Tool}|{error}"))
            Signal(session, Localizer.Instance.Format("{0} got the same error {1} times in a row with {2}.", session.Name, RepeatedErrors, last[0].Tool));
        foreach (var step in steps.Where(step => step is { WrittenFile: not null, Error: null }))
        {
            var file = step.WrittenFile!;
            if (_writes.TryGetValue(file, out var write) && write.Session != session.Id && (step.At - write.At).Duration() <= ConflictWindow
                && host.Sessions().FirstOrDefault(other => other.Id == write.Session) is { } other
                && _signalled.Add(string.Join('|', new[] { session.Id, write.Session }.Order()) + "|" + file.ToLowerInvariant()))
                Signal(session, Localizer.Instance.Format("Possible conflict: {0} and {1} both wrote {2}.", other.Name, session.Name, Path.GetFileName(file)));
            if (!_writes.TryGetValue(file, out write) || step.At >= write.At)
                _writes[file] = (session.Id, step.At);
        }
    }

    private void Signal(SupervisedSession session, string text)
    {
        Note(session, text);
        if (interrupt() != SupervisorInterruptLevel.OnRequest)
            Say(text);
    }

    private void Note(SupervisedSession session, string text, string? requestId = null) =>
        memory.Add(new SupervisorEntry(clock.GetUtcNow(), SupervisorEntryKind.Event, text, session.Id, requestId));

    private void Say(string text)
    {
        if (!memory.IsSilent)
            Notice?.Invoke(text);
    }
}
