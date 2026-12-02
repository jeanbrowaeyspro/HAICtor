using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace HAICtor.Updates;

/// <summary>
/// Bandeau en haut de la fenêtre principale tant qu'une mise à jour attend la fin des tâches des sessions : version,
/// sessions encore au travail, boutons Redémarrer maintenant et Annuler.
/// </summary>
public partial class UpdateBanner : UserControl
{
    private UpdateService? _updates;

    public UpdateBanner()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Mises à jour suivies : le bandeau apparaît et disparaît avec l'attente.</summary>
    public UpdateService? Updates
    {
        get => _updates;
        set
        {
            if (_updates is not null)
                _updates.PropertyChanged -= OnUpdatesChanged;
            _updates = value;
            DataContext = value;
            if (value is not null)
                value.PropertyChanged += OnUpdatesChanged;
            UpdateVisibility();
        }
    }

    private void OnUpdatesChanged(object? sender, PropertyChangedEventArgs e) => UpdateVisibility();

    private void UpdateVisibility() =>
        Visibility = _updates?.IsWaiting == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnRestartClick(object sender, RoutedEventArgs e) => _updates?.RestartNow();

    private void OnCancelClick(object sender, RoutedEventArgs e) => _updates?.CancelWait();
}
