using System.Collections.ObjectModel;
using HAICtor.Core.Localization;
using HAICtor.Core.Notifications;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Reminders;

/// <summary>Rappel qui sonne : affiché dans le bandeau jusqu'à une action de l'utilisateur.</summary>
public sealed class ReminderAlert
{
    public ReminderAlert(Reminder reminder, DateTimeOffset scheduled, bool missed, DateTimeOffset now, TimeZoneInfo zone)
    {
        Reminder = reminder;
        Scheduled = scheduled;
        Missed = missed;
        var text = Localizer.Instance;
        var local = ReminderText.Local(scheduled, zone);
        var time = ReminderText.Time(TimeOnly.FromDateTime(local));
        When = !missed ? time
            : local.Date == ReminderText.Local(now, zone).Date ? text.Format("scheduled at {0}", time)
            : text.Format("scheduled on {0}", ReminderText.Moment(scheduled, zone));
    }

    public Reminder Reminder { get; }

    public string Text => Reminder.Text;

    /// <summary>Heure prévue de l'échéance.</summary>
    public DateTimeOffset Scheduled { get; }

    /// <summary>Échéance passée pendant que le PC était en veille ou l'horloge déplacée.</summary>
    public bool Missed { get; }

    /// <summary>Heure prévue en clair : "9 h 00", ou "prévu à 9 h 00" pour un rappel manqué.</summary>
    public string When { get; }

    /// <summary>Titre du bandeau et de la notification : "Rappel de 9 h 00", "Rappel, prévu à 9 h 00".</summary>
    public string Title => Localizer.Instance.Format(Missed ? "Reminder, {0}" : "Reminder at {0}", When);

    /// <summary>Notification Windows : même texte que le bandeau, un clic ramène seulement la fenêtre.</summary>
    public WaitingAlert Notification => new(
        Guid.Empty,
        WaitingNotifier.Cut(Title, WaitingNotifier.MaxTitleLength),
        WaitingNotifier.Cut(Text, WaitingNotifier.MaxMessageLength));
}

/// <summary>
/// Fait sonner les rappels : une seule minuterie programmée sur la prochaine échéance (relancée au moins toutes les
/// heures pour rattraper une veille ou un saut d'horloge). Une échéance manquée ne sonne qu'une fois, même si
/// plusieurs sont passées, puis le rappel repart sur sa prochaine échéance à venir. Chaque changement est enregistré.
/// </summary>
public sealed class ReminderScheduler : IDisposable
{
    /// <summary>Retard au-delà duquel une échéance est signalée comme manquée ("prévu à ...").</summary>
    public static readonly TimeSpan MissedAfter = TimeSpan.FromMinutes(2);

    /// <summary>Attente maximale de la minuterie, pour revérifier après une veille ou un saut d'horloge non signalés.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromHours(1);

    private readonly ReminderStore _store;
    private readonly TimeProvider _clock;
    private SynchronizationContext? _context;
    private ITimer? _timer;

    public ReminderScheduler(ReminderStore store, TimeProvider? clock = null, TimeZoneInfo? zone = null)
    {
        _store = store;
        _clock = clock ?? TimeProvider.System;
        Zone = zone ?? _clock.LocalTimeZone;
        Reminders = new ObservableCollection<Reminder>(store.Load());
    }

    public TimeZoneInfo Zone { get; }

    public DateTimeOffset Now => _clock.GetUtcNow();

    public ObservableCollection<Reminder> Reminders { get; }

    /// <summary>Rappels qui sonnent, un par rappel, dans l'ordre où ils ont sonné.</summary>
    public ObservableCollection<ReminderAlert> Alerts { get; } = [];

    /// <summary>Un rappel vient de sonner : notification, son, clignotement de la barre des tâches.</summary>
    public event EventHandler<ReminderAlert>? Rang;

    /// <summary>Liste, état ou prochaine échéance modifiés.</summary>
    public event EventHandler? Changed;

    /// <summary>Prochain rappel à sonner, null si aucun rappel actif n'a d'échéance.</summary>
    public Reminder? Next => Reminders.Where(reminder => reminder.Due is not null).MinBy(reminder => reminder.Due);

    /// <summary>
    /// Démarrage : rien ne sonne. Les échéances passées pendant que HAICtor était fermé, un rappel qui sonnait encore
    /// à la fermeture et un report échu sont abandonnés, le rappel repart de sa prochaine échéance (désactivé s'il ne
    /// sonnera plus). Un report encore à venir est gardé. Les échéances reviennent sur le fil appelant.
    /// </summary>
    public void Start()
    {
        _context = SynchronizationContext.Current;
        var now = Now;
        var dropped = false;
        foreach (var reminder in Reminders.Where(reminder => reminder.Active))
        {
            if (reminder.SnoozedUntil > now || reminder is { Pending: null, SnoozedUntil: null, NextDue: { } next } && next > now)
                continue;
            reminder.Pending = null;
            reminder.SnoozedUntil = null;
            reminder.NextDue = reminder.NextAfter(now, Zone);
            reminder.Active = reminder.NextDue is not null;
            dropped = true;
        }
        if (dropped)
            Commit();
        else
            Arm();
    }

    /// <summary>
    /// Fait sonner les rappels arrivés à échéance, puis reprogramme la minuterie. À appeler aussi au retour de veille
    /// et quand l'horloge change.
    /// </summary>
    public void Check()
    {
        var now = Now;
        var due = Reminders.Where(reminder => reminder.Due <= now).ToList();
        foreach (var reminder in due)
        {
            DateTimeOffset scheduled;
            TimeSpan late;
            if (reminder.NextDue is { } next && next <= now)
            {
                scheduled = next;
                late = now - next;
                reminder.NextDue = reminder.NextAfter(now, Zone);
            }
            else
            {
                scheduled = reminder.Pending ?? reminder.SnoozedUntil!.Value;
                late = now - reminder.SnoozedUntil!.Value;
            }
            reminder.Pending = scheduled;
            reminder.SnoozedUntil = null;
            Ring(reminder, scheduled, late > MissedAfter, now);
        }
        if (due.Count > 0)
            Commit();
        else
            Arm();
    }

    /// <summary>"C'est fait" : l'échéance est acquittée ; un rappel qui ne sonnera plus est désactivé.</summary>
    public void Done(ReminderAlert alert)
    {
        var reminder = alert.Reminder;
        Release(reminder);
        if (reminder.NextDue is null)
            reminder.Active = false;
        Commit();
    }

    /// <summary>"Rappeler dans..." : le bandeau se ferme et le rappel sonne de nouveau après le délai.</summary>
    public void Snooze(ReminderAlert alert, TimeSpan delay)
    {
        Alerts.Remove(alert);
        alert.Reminder.SnoozedUntil = Now + delay;
        Commit();
    }

    public void Add(Reminder reminder)
    {
        Reset(reminder);
        Reminders.Add(reminder);
        Commit();
    }

    /// <summary>Remplace un rappel par sa version modifiée, qui repart de sa prochaine échéance.</summary>
    public void Replace(Reminder old, Reminder edited)
    {
        Release(old);
        Reset(edited);
        var index = Reminders.IndexOf(old);
        if (index < 0)
            Reminders.Add(edited);
        else
            Reminders[index] = edited;
        Commit();
    }

    public void Remove(Reminder reminder)
    {
        Release(reminder);
        Reminders.Remove(reminder);
        Commit();
    }

    /// <summary>Active (le rappel repart de sa prochaine échéance) ou désactive un rappel ("Désactiver ce rappel").</summary>
    public void SetActive(Reminder reminder, bool active)
    {
        reminder.Active = active;
        Release(reminder);
        Reset(reminder);
        Commit();
    }

    /// <summary>
    /// Texte de reminders.json pour la synchronisation (fin de ligne LF) : les définitions seulement, sans l'état
    /// d'échéance (prochaine échéance, rappel en cours ou reporté), propre à chaque poste.
    /// </summary>
    public byte[] ExportDefinitions()
    {
        var file = new ReminderStore.ReminderFile { Reminders = [.. Reminders.Select(Definition)] };
        return System.Text.Encoding.UTF8.GetBytes(
            System.Text.Json.JsonSerializer.Serialize(file, JsonFile.Options).ReplaceLineEndings("\n") + "\n");
    }

    /// <summary>
    /// Remplace les rappels par ceux reçus d'un autre poste. Un rappel inchangé garde son état d'échéance local, un rappel
    /// nouveau ou modifié repart de sa prochaine échéance. Rend faux si le texte est illisible.
    /// </summary>
    public bool ImportDefinitions(byte[] json)
    {
        ReminderStore.ReminderFile? received;
        try
        {
            received = System.Text.Json.JsonSerializer.Deserialize<ReminderStore.ReminderFile>(json, JsonFile.Options);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
        if (received is null)
            return false;
        var local = Reminders.ToDictionary(reminder => reminder.Id);
        var result = new List<Reminder>();
        foreach (var reminder in received.Reminders)
        {
            if (local.Remove(reminder.Id, out var existing) && Serialize(existing) == Serialize(reminder))
            {
                result.Add(existing);
                continue;
            }
            if (existing is not null)
                Release(existing);
            Reset(reminder);
            result.Add(reminder);
        }
        foreach (var removed in local.Values)
            Release(removed);
        Reminders.Clear();
        foreach (var reminder in result)
            Reminders.Add(reminder);
        Commit();
        return true;
    }

    private static Reminder Definition(Reminder reminder)
    {
        var copy = reminder.Copy();
        copy.NextDue = null;
        copy.Pending = null;
        copy.SnoozedUntil = null;
        return copy;
    }

    private static string Serialize(Reminder reminder) =>
        System.Text.Json.JsonSerializer.Serialize(Definition(reminder), JsonFile.Options);

    private void Reset(Reminder reminder)
    {
        reminder.Pending = null;
        reminder.SnoozedUntil = null;
        reminder.NextDue = reminder.Active ? reminder.NextAfter(Now, Zone) : null;
    }

    /// <summary>Retire le rappel du bandeau et oublie l'échéance qui sonnait ou était reportée.</summary>
    private void Release(Reminder reminder)
    {
        foreach (var alert in Alerts.Where(alert => alert.Reminder == reminder).ToList())
            Alerts.Remove(alert);
        reminder.Pending = null;
        reminder.SnoozedUntil = null;
    }

    private void Ring(Reminder reminder, DateTimeOffset scheduled, bool missed, DateTimeOffset now)
    {
        foreach (var previous in Alerts.Where(alert => alert.Reminder == reminder).ToList())
            Alerts.Remove(previous);
        var alert = new ReminderAlert(reminder, scheduled, missed, now, Zone);
        Alerts.Add(alert);
        Rang?.Invoke(this, alert);
    }

    private void Commit()
    {
        _store.Save(Reminders);
        Arm();
    }

    /// <summary>Programme l'unique minuterie sur la prochaine échéance, au plus tard dans une heure.</summary>
    private void Arm()
    {
        _timer?.Dispose();
        _timer = null;
        if (Next?.Due is { } due)
        {
            var wait = due - Now;
            wait = wait < TimeSpan.Zero ? TimeSpan.Zero : wait > MaxWait ? MaxWait : wait;
            var context = _context;
            _timer = _clock.CreateTimer(_ =>
            {
                if (context is null || SynchronizationContext.Current == context)
                    Check();
                else
                    context.Post(_ => Check(), null);
            }, null, wait, Timeout.InfiniteTimeSpan);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
