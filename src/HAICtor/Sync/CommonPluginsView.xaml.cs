using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Providers.Common.Plugins;

namespace HAICtor.Sync;

/// <summary>Plugins et mémoire de la source commune des agents. La logique est dans <see cref="CommonPluginsViewModel"/>.</summary>
public partial class CommonPluginsView : UserControl
{
    private readonly CommonPluginsViewModel _model;

    public CommonPluginsView(CommonPluginsViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        model.Reload();
    }

    private void OnEnableClick(object sender, RoutedEventArgs e) => _model.EnableAsync().Forget();

    private void OnDisableClick(object sender, RoutedEventArgs e) => _model.DisableAsync().Forget();

    private void OnSyncClick(object sender, RoutedEventArgs e) => _model.SyncAsync().Forget();

    private void OnUseDefaultListClick(object sender, RoutedEventArgs e) => _model.UseDefaultListAsync().Forget();

    private void OnAddSourceClick(object sender, RoutedEventArgs e) => _model.AddSourceAsync().Forget();

    private void OnInstallClick(object sender, RoutedEventArgs e) => _model.InstallAsync().Forget();

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PluginChoiceRow row)
            _model.RemoveAsync(row).Forget();
    }

    private void OnShareMemoryClick(object sender, RoutedEventArgs e) => _model.ShareMemoryAsync().Forget();

    private void OnUnshareMemoryClick(object sender, RoutedEventArgs e) => _model.UnshareMemoryAsync().Forget();
}
