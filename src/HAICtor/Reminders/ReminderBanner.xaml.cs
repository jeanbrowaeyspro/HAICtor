using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Reminders;

namespace HAICtor.Reminders;

/// <summary>
/// Bandeau des rappels qui sonnent, en haut de la fenêtre principale : cloche animée, heure prévue, texte, et les
/// actions C'est fait, Rappeler dans 5 min / 15 min / 1 h, Désactiver ce rappel.
/// </summary>
public partial class ReminderBanner : UserControl
{
    private ReminderScheduler? _scheduler;

    public ReminderBanner() => InitializeComponent();

    /// <summary>Rappels affichés, ceux du planificateur qui sonnent.</summary>
    public ReminderScheduler? Scheduler
    {
        get => _scheduler;
        set
        {
            _scheduler = value;
            Alerts.ItemsSource = value?.Alerts;
        }
    }

    private static ReminderAlert AlertOf(object sender) => (ReminderAlert)((FrameworkElement)sender).DataContext;

    private void OnDoneClick(object sender, RoutedEventArgs e) => _scheduler?.Done(AlertOf(sender));

    private void OnSnoozeClick(object sender, RoutedEventArgs e) =>
        _scheduler?.Snooze(AlertOf(sender), TimeSpan.FromMinutes(int.Parse((string)((FrameworkElement)sender).Tag, CultureInfo.InvariantCulture)));

    private void OnDisableClick(object sender, RoutedEventArgs e) => _scheduler?.SetActive(AlertOf(sender).Reminder, false);
}
