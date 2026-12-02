using System.Media;
using System.Windows;
using System.Windows.Interop;
using HAICtor.Core.Notifications;
using HAICtor.Core.Reminders;
using Microsoft.Win32;

namespace HAICtor.Reminders;

/// <summary>Son de cloche d'un rappel.</summary>
public interface IBellSound
{
    void Play();
}

/// <summary>Son de cloche intégré à HAICtor (Ressources\bell.wav, généré par make_bell.py), joué sans attendre sa fin.</summary>
public sealed class BellSound : IBellSound, IDisposable
{
    public const string ResourceName = "HAICtor.bell.wav";

    private SoundPlayer? _player;

    /// <summary>Son intégré, lu dans les ressources de HAICtor.</summary>
    public static Stream Open() => typeof(BellSound).Assembly.GetManifestResourceStream(ResourceName)!;

    public void Play()
    {
        _player ??= new SoundPlayer(Open());
        _player.Play();
    }

    public void Dispose()
    {
        _player?.Stream?.Dispose();
        _player?.Dispose();
    }
}

/// <summary>
/// Fait sonner les rappels dans la fenêtre principale : notification Windows, son de cloche si le rappel le demande,
/// bouton de la barre des tâches qui clignote si la fenêtre n'est pas au premier plan (elle n'y est jamais forcée).
/// Revérifie les échéances au réveil du PC et quand l'horloge change.
/// </summary>
internal sealed class ReminderRinger : IDisposable
{
    private readonly ReminderScheduler _scheduler;
    private readonly Window _window;
    private readonly Action<WaitingAlert> _notify;
    private readonly IBellSound _bell;
    private bool _started;

    public ReminderRinger(ReminderScheduler scheduler, Window window, Action<WaitingAlert> notify, IBellSound bell)
    {
        _scheduler = scheduler;
        _window = window;
        _notify = notify;
        _bell = bell;
        _scheduler.Rang += OnRang;
    }

    /// <summary>Lance le planificateur : les rappels manqués pendant que HAICtor était fermé sonnent aussitôt.</summary>
    public void Start()
    {
        _started = true;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.TimeChanged += OnTimeChanged;
        _scheduler.Start();
    }

    private void OnRang(object? sender, ReminderAlert alert)
    {
        _notify(alert.Notification);
        if (alert.Reminder.Bell)
            _bell.Play();
        var handle = new WindowInteropHelper(_window).Handle;
        if (!_window.IsActive && handle != IntPtr.Zero)
            NativeMethods.FlashUntilActivated(handle);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            CheckLater();
    }

    private void OnTimeChanged(object? sender, EventArgs e) => CheckLater();

    /// <summary>Événements du système reçus sur leur propre fil : vérification faite sur celui de la fenêtre.</summary>
    private void CheckLater() => _window.Dispatcher.BeginInvoke(() =>
    {
        if (_started)
            _scheduler.Check();
    });

    public void Dispose()
    {
        _scheduler.Rang -= OnRang;
        if (!_started)
            return;
        _started = false;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.TimeChanged -= OnTimeChanged;
    }
}
