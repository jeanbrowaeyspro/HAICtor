using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Providers.Common;

namespace HAICtor.Sync;

/// <summary>Rubrique "Source commune des agents" de l'onglet Synchronisation. La logique est dans <see cref="CommonSourceViewModel"/>.</summary>
public partial class CommonSourceView : UserControl
{
    private readonly CommonSourceViewModel _model;

    public CommonSourceView(CommonSourceViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        if (model.Plugins is { } plugins)
            PluginsHost.Content = new CommonPluginsView(plugins);
        // Fichiers changés à la main ou proposition rendue depuis la dernière ouverture des Paramètres.
        model.Reload();
    }

    private void OnEnableClick(object sender, RoutedEventArgs e) => _model.Enable();

    private void OnOpenProposalClick(object sender, RoutedEventArgs e)
    {
        if (_model.ProposalFolder is { } folder)
            ShellLauncher.Open(folder);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _model.Reload();

    private void OnValidateClick(object sender, RoutedEventArgs e) => _model.Validate();

    private void OnDiscardClick(object sender, RoutedEventArgs e) => _model.Discard();

    private void OnRepairClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is AgentLinkRow row)
            _model.Repair(row);
    }

    private void OnDisableClick(object sender, RoutedEventArgs e) => _model.DisableAsync().Forget();
}
