using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.ViewModels;

namespace HAICtor.Core.Notifications;

/// <summary>Ce qu'une session en attente demande à l'utilisateur.</summary>
public enum WaitReason
{
    /// <summary>Claude Code a fini son tour et attend la réponse de l'utilisateur.</summary>
    Finished,

    /// <summary>Claude Code pose une question à l'utilisateur.</summary>
    Question,

    /// <summary>Claude Code attend la validation d'une autorisation d'outil.</summary>
    Permission,
}

/// <summary>Notification à afficher : session ouverte par un clic, titre et texte, sessions signalées (vide hors attente).</summary>
public sealed record WaitingAlert(Guid SessionId, string Title, string Message)
{
    public IReadOnlyList<WaitingItem> Items { get; init; } = [];

    /// <summary>Égalité sur le texte affiché : les sessions signalées ne servent qu'à l'annonce vocale.</summary>
    public bool Equals(WaitingAlert? other) =>
        other is not null && (SessionId, Title, Message) == (other.SessionId, other.Title, other.Message);

    public override int GetHashCode() => HashCode.Combine(SessionId, Title, Message);
}

/// <summary>Session signalée : nom affiché, raison de l'attente, temps d'attente pour une relance (null sinon).</summary>
public sealed record WaitingItem(Guid SessionId, string Name, WaitReason Reason, TimeSpan? Waited = null);

/// <summary>Affichage des notifications Windows ; remplacé par un faux dans les tests.</summary>
public interface INotificationDisplay : IDisposable
{
    void Show(WaitingAlert alert);

    /// <summary>L'utilisateur est revenu dans HAICtor : les notifications affichées ne servent plus.</summary>
    void Withdraw();

    /// <summary>L'utilisateur a cliqué sur la notification de cette session.</summary>
    event EventHandler<Guid>? Clicked;
}

/// <summary>
/// Décide quand prévenir l'utilisateur qu'une session l'attend ou a fini sa réponse : une seule fois par passage
/// en attente ou d'"en cours" à "réponse finie", après un délai d'apaisement (une session repartie entre-temps n'est pas signalée), en regroupant
/// les sessions passées en attente en même temps. Une session affichée dans la fenêtre active n'est pas signalée.
/// Une session qui attend toujours après le délai de relance est signalée une seconde fois, avec le temps d'attente,
/// une seule fois par attente.
/// Sans minuterie propre : l'appelant appelle <see cref="Flush"/> à partir de <see cref="DueAt"/>.
/// </summary>
public sealed class WaitingNotifier
{
    /// <summary>Calme exigé depuis le dernier passage en attente avant d'afficher.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>Attente maximale depuis le premier passage en attente, même si d'autres arrivent.</summary>
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);

    /// <summary>Longueurs maximales acceptées par la zone de notification de Windows.</summary>
    public const int MaxTitleLength = 63;

    public const int MaxMessageLength = 255;

    private readonly Func<bool> _enabled;
    private readonly Func<Guid, bool> _inView;
    private readonly Dictionary<Guid, SessionState> _states = [];
    private readonly Func<TimeSpan> _reminder;
    private readonly List<Waiting> _pending = [];
    private readonly Dictionary<Guid, Waiting> _waiting = [];
    private DateTimeOffset _firstAt;
    private DateTimeOffset _lastAt;

    /// <param name="enabled">Réglages de l'utilisateur (notification ou annonce vocale), relus à chaque décision.</param>
    /// <param name="inView">Vrai si la session est affichée dans la fenêtre de HAICtor et que celle-ci est active.</param>
    /// <param name="reminder">Délai de relance d'une attente, relu à chaque décision ; zéro pour ne jamais relancer.</param>
    public WaitingNotifier(Func<bool> enabled, Func<Guid, bool> inView, Func<TimeSpan>? reminder = null)
    {
        _enabled = enabled;
        _inView = inView;
        _reminder = reminder ?? (() => TimeSpan.Zero);
    }

    /// <summary>Heure à laquelle appeler <see cref="Flush"/>, null si rien n'est en attente d'affichage.</summary>
    public DateTimeOffset? DueAt
    {
        get
        {
            var due = PendingDue;
            if (NextReminder() is { } reminder && (due is null || reminder < due))
                due = reminder;
            return due;
        }
    }

    /// <summary>Heure de la première notification des sessions passées en attente, null s'il n'y en a pas.</summary>
    private DateTimeOffset? PendingDue
    {
        get
        {
            if (_pending.Count == 0)
                return null;
            var settled = _lastAt + SettleDelay;
            var latest = _firstAt + MaxDelay;
            return settled < latest ? settled : latest;
        }
    }

    /// <summary>Heure de la prochaine relance, null sans attente à relancer ou sans relance.</summary>
    private DateTimeOffset? NextReminder()
    {
        var delay = _reminder();
        var since = _waiting.Values.Where(w => !w.Reminded).Select(w => (DateTimeOffset?)w.Since).Min();
        return delay > TimeSpan.Zero && since is { } first ? first + delay : null;
    }

    /// <summary>
    /// Nouvel état d'une session. Le premier état connu d'une session (lancement, reprise) ne déclenche rien :
    /// seuls un passage en attente (question, autorisation, menu du terminal), aussi depuis une session inactive
    /// (confiance du dossier au démarrage), et un passage d'"en cours" à "réponse finie" sont signalés. Une réponse
    /// vue entre-temps (session inactive) ne l'est plus.
    /// </summary>
    public void Update(Guid sessionId, string name, SessionState state, WaitReason reason, DateTimeOffset now)
    {
        var known = _states.TryGetValue(sessionId, out var previous);
        _states[sessionId] = state;
        if (state != SessionState.WaitingForInput)
            _waiting.Remove(sessionId);
        else if (_waiting.TryGetValue(sessionId, out var waiting))
            _waiting[sessionId] = waiting with { Name = name, Reason = reason };
        else
            _waiting[sessionId] = new Waiting(sessionId, name, reason, now);
        var index = _pending.FindIndex(w => w.SessionId == sessionId);
        if (state == SessionState.Finished)
            reason = WaitReason.Finished;
        else if (state != SessionState.WaitingForInput)
        {
            if (index >= 0)
                _pending.RemoveAt(index);
            return;
        }
        if (index >= 0)
        {
            _pending[index] = _pending[index] with { Name = name, Reason = reason };
            return;
        }
        if (!known || (state == SessionState.Finished ? previous != SessionState.Running : previous == SessionState.WaitingForInput)
            || !_enabled())
            return;
        if (_pending.Count == 0)
            _firstAt = now;
        _lastAt = now;
        _pending.Add(new Waiting(sessionId, name, reason, now));
    }

    /// <summary>Session arrêtée : plus rien à signaler pour elle, son prochain lancement repart de zéro.</summary>
    public void Forget(Guid sessionId)
    {
        _states.Remove(sessionId);
        _waiting.Remove(sessionId);
        _pending.RemoveAll(w => w.SessionId == sessionId);
    }

    /// <summary>
    /// Notification à afficher si le délai est écoulé (une seule pour toutes les sessions en attente), sinon null.
    /// Les sessions déjà affichées à l'utilisateur, ou toutes si le réglage est désactivé, sont écartées ; une relance
    /// écartée ne revient pas.
    /// </summary>
    public WaitingAlert? Flush(DateTimeOffset now)
    {
        if (DueAt is not { } due || now < due)
            return null;
        List<Waiting> waiting = [];
        if (PendingDue is { } pending && now >= pending)
        {
            waiting.AddRange(_pending);
            _pending.Clear();
        }
        var delay = _reminder();
        if (delay > TimeSpan.Zero)
        {
            foreach (var late in _waiting.Values.Where(w => !w.Reminded && now >= w.Since + delay).ToList())
            {
                _waiting[late.SessionId] = late with { Reminded = true };
                waiting.Add(late with { Waited = now - late.Since });
            }
        }
        waiting = _enabled() ? [.. waiting.Where(w => !_inView(w.SessionId))] : [];
        return waiting.Count == 0 ? null : Alert(waiting);
    }

    /// <summary>Une session : son nom et ce qu'elle attend ; plusieurs : leur nombre et leurs noms, clic sur la première.</summary>
    private static WaitingAlert Alert(IReadOnlyList<Waiting> waiting) =>
        Message(waiting) with { Items = [.. waiting.Select(w => new WaitingItem(w.SessionId, w.Name, w.Reason, w.Waited))] };

    private static WaitingAlert Message(IReadOnlyList<Waiting> waiting)
    {
        var text = Localizer.Instance;
        if (waiting.Count == 1)
        {
            var single = waiting[0];
            var reason = text[ReasonKey(single.Reason)];
            if (single.Waited is { } waited)
                reason = text.Format("{0} Waiting for {1}.", reason, DashboardCard.DurationText(waited));
            return new WaitingAlert(single.SessionId, CutStart(single.Name, MaxTitleLength), Cut(reason, MaxMessageLength));
        }
        var first = waiting.FirstOrDefault(w => w.Reason == WaitReason.Permission) ?? waiting[0];
        var message = text.Format("{0} sessions are waiting for you: {1}", waiting.Count, string.Join(", ", waiting.Select(w => w.Name)));
        return new WaitingAlert(first.SessionId, "HAICtor", Cut(message, MaxMessageLength));
    }

    private static string ReasonKey(WaitReason reason) => reason switch
    {
        WaitReason.Permission => "Claude Code is waiting for your permission.",
        WaitReason.Question => "Claude Code is asking you a question.",
        _ => "Claude Code has finished and is waiting for your reply.",
    };

    internal static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    /// <summary>Coupé par le début : un long chemin garde le projet et le nom de la session.</summary>
    private static string CutStart(string text, int length) => text.Length <= length ? text : "…" + text[^(length - 1)..];

    /// <param name="Since">Début de l'attente.</param>
    /// <param name="Reminded">Relance déjà faite pour cette attente.</param>
    /// <param name="Waited">Temps d'attente annoncé par une relance, null pour la première notification.</param>
    private sealed record Waiting(Guid SessionId, string Name, WaitReason Reason, DateTimeOffset Since, bool Reminded = false, TimeSpan? Waited = null);
}
