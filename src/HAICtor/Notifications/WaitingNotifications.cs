using System.Windows;
using System.Windows.Threading;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;
using HAICtor.Core.Supervision;
using HAICtor.Core.ViewModels;
using HAICtor.Audio;
using HAICtor.Sessions;

namespace HAICtor.Notifications;

/// <summary>
/// Relie les sessions actives aux notifications Windows : chaque relecture d'activité passe par
/// <see cref="WaitingNotifier"/>, une minuterie affiche la notification à l'échéance, un clic ramène la fenêtre au
/// premier plan sur la session concernée. Les mêmes sessions sont annoncées à voix haute par <see cref="WaitingAnnouncer"/>
/// si l'annonce vocale est réglée.
/// </summary>
internal sealed class WaitingNotifications : IDisposable
{
    private static readonly TimeSpan MinimumWait = TimeSpan.FromMilliseconds(50);

    private readonly SessionManager _sessions;
    private readonly SidebarViewModel _sidebar;
    private readonly Window _window;
    private readonly INotificationDisplay _display;
    private readonly TimeProvider _clock;
    private readonly DispatcherTimer _timer;
    private readonly AppSettings _settings;

    /// <param name="speech">Lecture à voix haute des annonces.</param>
    public WaitingNotifications(SessionManager sessions, SidebarViewModel sidebar, AppSettings settings, Window window,
        INotificationDisplay display, ISpeech speech, TimeProvider? clock = null)
    {
        _sessions = sessions;
        _sidebar = sidebar;
        _settings = settings;
        _window = window;
        _display = display;
        _clock = clock ?? TimeProvider.System;
        Notifier = new WaitingNotifier(() => settings.NotifyWhenSessionWaits || settings.GetAnnounce() != AnnounceMode.None, IsInView,
            settings.GetNotifyAgainDelay);
        Announcer = new WaitingAnnouncer(speech, _clock, Spoken, IsInView, () => settings.TurnSummaryModel.Length > 0,
            () => Supervisor is { IsActive: true } || _sessions.Running.Any(running => running.Chat.Dictation.IsActive || running.Chat.Conversation is { IsActive: true }), SystemAttention.MicrophoneBusy, SystemAttention.DoNotDisturb);
        _sessions.SummaryArrived += OnSummaryArrived;
        _timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher);
        _timer.Tick += (_, _) => Flush();
        _sessions.ActivityChanged += OnActivityChanged;
        _sidebar.SessionStateChanged += OnSessionStateChanged;
        _display.Clicked += OnClicked;
        _window.Activated += OnWindowActivated;
    }

    public WaitingNotifier Notifier { get; }

    /// <summary>Superviseur vocal : ses annonces suspendues le restent, et sa conversation ouverte dit elle-même les annonces.</summary>
    public Supervisor? Supervisor { get; set; }

    public WaitingAnnouncer Announcer { get; }

    /// <summary>Session lancée telle qu'il faut l'annoncer : nom court, attente toujours en cours (réponse pas encore vue), résumé. Les sessions Mistral n'ont pas d'annonce.</summary>
    private SpokenSession? Spoken(Guid sessionId) =>
        _sessions.Running.FirstOrDefault(running => running.Session.Id == sessionId)?.Session is { Provider: not SessionProvider.Mistral } session
            ? new SpokenSession(session.Name, session.State is SessionState.WaitingForInput or SessionState.Finished, session.Summary)
            : null;

    private void OnSummaryArrived(object? sender, Session session) => Announcer.OnSummary();

    /// <summary>La session est sous les yeux de l'utilisateur : fenêtre active, non réduite, qui l'affiche.</summary>
    private bool IsInView(Guid sessionId) =>
        _window.IsActive && _window.WindowState != WindowState.Minimized && _sessions.ShownSession?.Session.Id == sessionId;

    private void OnActivityChanged(object? sender, IRunningSession running)
    {
        Notifier.Update(running.Session.Id, _sidebar.PathOf(running.Session), running.Session.State, running.WaitReason, _clock.GetUtcNow());
        Schedule();
    }

    private void OnSessionStateChanged(object? sender, Session session)
    {
        if (session.State == SessionState.Ended)
            Notifier.Forget(session.Id);
    }

    /// <summary>Affiche la notification due, puis prévoit la suivante.</summary>
    internal void Flush()
    {
        _timer.Stop();
        if (Notifier.Flush(_clock.GetUtcNow()) is { } alert)
        {
            if (_settings.NotifyWhenSessionWaits)
                _display.Show(alert);
            Announce(Announced(alert.Items, _settings.GetAnnounce()));
        }
        Schedule();
    }

    private void Announce(IReadOnlyList<WaitingItem> items)
    {
        if (Supervisor is not { IsEnabled: true } supervisor || supervisor is { IsSilent: false, IsActive: false })
        {
            Announcer.Announce(items);
            return;
        }
        if (supervisor.IsSilent)
            return;
        var live = items.Select(item => (Item: item, Session: Spoken(item.SessionId))).Where(pair => pair.Session is { Waiting: true })
            .Select(pair => (pair.Item, pair.Session!)).ToList();
        if (live.Count > 0)
            supervisor.Announce(WaitingAnnouncer.Text(live));
    }

    /// <summary>Sessions à annoncer selon le réglage : aucune, les attentes seules, ou aussi les fins de tour.</summary>
    internal static IReadOnlyList<WaitingItem> Announced(IReadOnlyList<WaitingItem> items, AnnounceMode mode) => mode switch
    {
        AnnounceMode.None => [],
        AnnounceMode.Waits => [.. items.Where(item => item.Reason != WaitReason.Finished)],
        _ => items,
    };

    private void Schedule()
    {
        if (Notifier.DueAt is not { } due)
        {
            _timer.Stop();
            return;
        }
        var wait = due - _clock.GetUtcNow();
        _timer.Interval = wait > MinimumWait ? wait : MinimumWait;
        _timer.Start();
    }

    /// <summary>
    /// Notification hors attente (fin d'installation des prérequis, session ouverte par un autre logiciel) : un clic
    /// ramène la fenêtre, sur la session <paramref name="sessionId"/> s'il y en a une.
    /// </summary>
    public void ShowMessage(string title, string message, Guid sessionId = default) => _display.Show(new WaitingAlert(sessionId, title, message));

    /// <summary>Clic sur la notification : fenêtre restaurée et activée, session sélectionnée et affichée.</summary>
    private void OnClicked(object? sender, Guid sessionId)
    {
        _window.Show();
        _window.BringToFront();
        if (sessionId != Guid.Empty)
            _sidebar.Select(sessionId);
    }

    private void OnWindowActivated(object? sender, EventArgs e) => _display.Withdraw();

    public void Dispose()
    {
        _timer.Stop();
        Announcer.Dispose();
        _sessions.SummaryArrived -= OnSummaryArrived;
        _sessions.ActivityChanged -= OnActivityChanged;
        _sidebar.SessionStateChanged -= OnSessionStateChanged;
        _display.Clicked -= OnClicked;
        _window.Activated -= OnWindowActivated;
        _display.Dispose();
    }
}
