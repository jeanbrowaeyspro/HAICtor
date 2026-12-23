using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers.Common;
using HAICtor.Core.Sync;
using HAICtor.Core.ViewModels;
using HAICtor.Dialogs;

namespace HAICtor.Sync;

/// <summary>Onglet Synchronisation des Paramètres : compte GitHub, dépôt, état de la synchronisation et conflits.</summary>
public partial class ConfigSyncView : UserControl
{
    private readonly ConfigSyncViewModel _model;
    private readonly IDialogs _dialogs;

    public ConfigSyncView(ConfigSyncViewModel model, IDialogs? dialogs = null, CommonSourceViewModel? commonSource = null)
    {
        _model = model;
        _dialogs = dialogs ?? new WpfDialogs();
        InitializeComponent();
        DataContext = model;
        if (commonSource is null)
            CommonSourceHost.Visibility = Visibility.Collapsed;
        else
            CommonSourceHost.Content = new CommonSourceView(commonSource);
        // Le code reçu de GitHub est sélectionné, prêt à être copié.
        Loaded += (_, _) => model.PropertyChanged += OnModelChanged;
        Unloaded += (_, _) => model.PropertyChanged -= OnModelChanged;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConfigSyncViewModel.DeviceCode) && _model.DeviceCode is not null)
        {
            DeviceCodeBox.Focus();
            DeviceCodeBox.SelectAll();
        }
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e) => await _model.ConnectAsync();

    private void OnCancelConnectClick(object sender, RoutedEventArgs e) => _model.CancelConnect();

    private void OnOpenGitHubClick(object sender, RoutedEventArgs e) =>
        ShellLauncher.Open(_model.DeviceUrl);

    private async void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (_dialogs.Confirm(Localizer.Instance["Disconnect"],
                Localizer.Instance["Disconnect GitHub CLI from this account? The synchronization stops until you connect again."]))
            await _model.DisconnectAsync();
    }

    private async void OnRefreshRepositoriesClick(object sender, RoutedEventArgs e) => await _model.LoadRepositoriesAsync();

    private async void OnUseRepositoryClick(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedRepository is { } repository)
            await _model.UseRepositoryAsync(repository);
    }

    private async void OnCreateRepositoryClick(object sender, RoutedEventArgs e) => await _model.CreateRepositoryAsync();

    private async void OnSyncNowClick(object sender, RoutedEventArgs e) => await _model.SyncNowAsync();

    private async void OnKeepLocalClick(object sender, RoutedEventArgs e) => await _model.ResolveConflictsAsync(keepLocal: true);

    private async void OnTakeRemoteClick(object sender, RoutedEventArgs e) => await _model.ResolveConflictsAsync(keepLocal: false);
}
