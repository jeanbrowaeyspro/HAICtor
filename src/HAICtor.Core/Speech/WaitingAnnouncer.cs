using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Threading;

namespace HAICtor.Core.Speech;

/// <summary>Lecture d'une phrase à voix haute ; remplacée par une fausse dans les tests.</summary>
public interface ISpeech
{
    /// <summary>Lit <paramref name="text"/> ; <paramref name="done"/> est appelé à la fin de la lecture ou sur un échec, sur le fil de l'appelant.</summary>
    void Speak(string text, Action done);
}

/// <summary>Session à annoncer telle qu'elle est au moment de parler : nom court, attente toujours en cours, résumé.</summary>
public sealed record SpokenSession(string Name, bool Waiting, TurnSummary? Summary);

/// <summary>
/// Annonce vocale des sessions signalées par <see cref="WaitingNotifier"/> : une annonce à la fois, dans l'ordre
/// d'arrivée. Une annonce attend la phrase "SAY" du résumé de chaque session (au plus <see cref="SayTimeout"/>, texte fixe
/// au-delà), attend la fin d'une dictée ou d'une conversation vocale, est abandonnée si le micro est pris par une autre application ou en mode
/// "Ne pas déranger", et perd les sessions qui n'attendent plus ou qui sont affichées dans la fenêtre active.
/// </summary>
/// <param name="speech">Lecture à voix haute.</param>
/// <param name="clock">Horloge des minuteries.</param>
/// <param name="session">Session à annoncer, null si elle n'est plus lancée.</param>
/// <param name="inView">Vrai si la session est affichée dans la fenêtre active de HAICtor : elle n'est pas annoncée.</param>
/// <param name="expectSay">Vrai si un modèle de résumé est choisi : sans lui, aucune phrase n'est attendue.</param>
/// <param name="dictating">Vrai pendant une dictée ou une conversation vocale.</param>
/// <param name="micBusy">Vrai si le micro est pris par une autre application.</param>
/// <param name="doNotDisturb">Vrai en mode "Ne pas déranger" de Windows.</param>
public sealed class WaitingAnnouncer(ISpeech speech, TimeProvider clock, Func<Guid, SpokenSession?> session, Func<Guid, bool> inView, Func<bool> expectSay,
    Func<bool> dictating, Func<bool> micBusy, Func<bool> doNotDisturb) : IDisposable
{
    private readonly Func<Guid, bool> _inView = inView;

    /// <summary>Attente maximale de la phrase du résumé.</summary>
    public static readonly TimeSpan SayTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Intervalle de vérification de la fin d'une dictée.</summary>
    public static readonly TimeSpan DictationPoll = TimeSpan.FromMilliseconds(500);

    /// <summary>Phrases au plus dans une annonce de plusieurs sessions.</summary>
    public const int MaxSentences = 3;

    private readonly Queue<Announcement> _queue = [];
    private ITimer? _timer;
    private bool _disposed;

    /// <summary>Vrai pendant la lecture d'une annonce.</summary>
    public bool IsSpeaking { get; private set; }

    /// <summary>Annonce des sessions signalées, lue dès que possible.</summary>
    public void Announce(IReadOnlyList<WaitingItem> items)
    {
        if (items.Count == 0)
            return;
        _queue.Enqueue(new Announcement(items, null, clock.GetUtcNow() + SayTimeout));
        Next();
    }

    /// <summary>Phrase libre (point de situation), lue à son tour.</summary>
    public void Say(string text)
    {
        _queue.Enqueue(new Announcement([], text, clock.GetUtcNow()));
        Next();
    }

    /// <summary>Résumé d'une session arrivé : l'annonce qui l'attendait peut partir.</summary>
    public void OnSummary() => Next();

    private void Next()
    {
        if (IsSpeaking || _disposed)
            return;
        DisposeTimer();
        while (_queue.TryPeek(out var next))
        {
            var now = clock.GetUtcNow();
            List<(WaitingItem Item, SpokenSession Session)> live = [];
            if (next.Text is null)
            {
                live = [.. next.Items.Select(item => (item, session(item.SessionId)))
                    .Where(pair => pair.Item2 is { Waiting: true } && !_inView(pair.item.SessionId))
                    .Select(pair => (pair.item, pair.Item2!))];
                if (live.Count == 0)
                {
                    _queue.Dequeue();
                    continue;
                }
                if (now < next.SayDeadline && expectSay() && live.Any(pair => NeedsSay(pair.Item) && pair.Session.Summary?.Say is null))
                {
                    _timer = clock.CreateUiTimer(Next, next.SayDeadline - now, Timeout.InfiniteTimeSpan);
                    return;
                }
            }
            if (dictating())
            {
                _timer = clock.CreateUiTimer(Next, DictationPoll, Timeout.InfiniteTimeSpan);
                return;
            }
            _queue.Dequeue();
            if (micBusy() || doNotDisturb())
            {
                Log.Info("Annonce vocale abandonnée : micro pris par une autre application ou mode \"Ne pas déranger\".");
                continue;
            }
            IsSpeaking = true;
            speech.Speak(next.Text ?? Text(live), () =>
            {
                IsSpeaking = false;
                Next();
            });
            return;
        }
    }

    /// <summary>Une phrase est attendue pour une question ou une autorisation, pas pour une fin de tour ni une relance.</summary>
    private static bool NeedsSay(WaitingItem item) => item.Reason != WaitReason.Finished && item.Waited is null;

    /// <summary>Texte de l'annonce : la phrase d'une session, ou leur nombre puis trois phrases au plus.</summary>
    public static string Text(IReadOnlyList<(WaitingItem Item, SpokenSession Session)> live)
    {
        var text = Localizer.Instance;
        if (live.Count == 1)
            return Sentence(live[0].Item, live[0].Session);
        var sentences = live.Take(MaxSentences).Select(pair => Sentence(pair.Item, pair.Session)).Prepend(text.Format("{0} sessions are waiting for you.", live.Count));
        if (live.Count > MaxSentences)
            sentences = sentences.Append(text.Format("And {0} more.", live.Count - MaxSentences));
        return string.Join(' ', sentences);
    }

    /// <summary>Phrase d'une session : nom court, phrase du résumé ou texte fixe de la raison, risque, temps d'attente d'une relance.</summary>
    public static string Sentence(WaitingItem item, SpokenSession session)
    {
        var text = Localizer.Instance;
        var summary = session.Summary;
        var sentence = item.Reason switch
        {
            WaitReason.Finished => text.Format("{0} has finished.", session.Name),
            _ when summary?.Say is { Length: > 0 } say => session.Name + " " + say.TrimEnd('.', ' ') + ".",
            WaitReason.Permission => text.Format("{0} is waiting for your permission.", session.Name),
            _ => text.Format("{0} is asking you a question.", session.Name),
        };
        if (item.Reason == WaitReason.Permission)
        {
            sentence = summary?.Risk switch
            {
                PermissionRisk.Read => text.Format("{0}, no risk.", sentence.TrimEnd('.')),
                PermissionRisk.Delete => text.Format("Warning, deletion. {0}", sentence),
                _ => sentence,
            };
        }
        return item.Waited is { } waited ? text.Format("Still waiting for {0}. {1}", Duration(waited), sentence) : sentence;
    }

    /// <summary>Durée dite à voix haute : minutes, ou heures et minutes.</summary>
    public static string Duration(TimeSpan span)
    {
        var text = Localizer.Instance;
        var minutes = Math.Max(1, (int)span.TotalMinutes);
        if (minutes < 60)
            return minutes == 1 ? text["1 minute"] : text.Format("{0} minutes", minutes);
        var hours = minutes / 60;
        var hoursText = hours == 1 ? text["1 hour"] : text.Format("{0} hours", hours);
        return minutes % 60 == 0 ? hoursText : hoursText + " " + (minutes % 60);
    }

    private void DisposeTimer()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose()
    {
        _disposed = true;
        DisposeTimer();
        _queue.Clear();
    }

    /// <param name="Items">Sessions signalées, vide pour une phrase libre.</param>
    /// <param name="Text">Phrase libre, null pour une annonce de sessions.</param>
    /// <param name="SayDeadline">Heure au-delà de laquelle la phrase du résumé n'est plus attendue.</param>
    private sealed record Announcement(IReadOnlyList<WaitingItem> Items, string? Text, DateTimeOffset SayDeadline);
}
