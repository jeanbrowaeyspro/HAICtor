using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.ClaudeCode;

namespace HAICtor.ClaudeCode;

/// <summary>
/// Bandeau en haut de la fenêtre principale quand Claude Code a changé et qu'une fonction de HAICtor est dégradée :
/// version installée, familles touchées, boutons Détail et Fermer. Masqué quand le réglage est décoché.
/// </summary>
public partial class ClaudeCodeBanner : UserControl
{
    private ClaudeCodeWatch? _watch;

    public ClaudeCodeBanner()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
    }

    /// <summary>Alerte suivie : le bandeau apparaît et disparaît avec elle.</summary>
    public ClaudeCodeWatch? Watch
    {
        get => _watch;
        set
        {
            if (_watch is not null)
                _watch.PropertyChanged -= OnWatchChanged;
            _watch = value;
            DataContext = value;
            if (value is not null)
                value.PropertyChanged += OnWatchChanged;
            UpdateVisibility();
        }
    }

    private void OnWatchChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateVisibility();

    private void UpdateVisibility() =>
        Visibility = _watch?.IsBannerVisible == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnDetailsClick(object sender, RoutedEventArgs e)
    {
        if (_watch is not null)
            ClaudeCodeDetail.CreateDialog(_watch).ShowModal();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => _watch?.Dismiss();
}
