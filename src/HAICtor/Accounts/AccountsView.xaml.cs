using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Accounts;
using HAICtor.Core.Diagnostics;
using HAICtor.Sync;

namespace HAICtor.Accounts;

/// <summary>Écran Connexions : comptes de Claude Code et des autres agents, compte GitHub de GitHub CLI.</summary>
public partial class AccountsView : UserControl
{
    private readonly AccountsViewModel _model;

    public AccountsView(AccountsViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        if (model.Sync is { } sync)
            GitHubHost.Content = new ConfigSyncView(sync);
    }

    private bool _activated;

    /// <summary>Onglet Connexions des Paramètres : état de Claude Code lu à son premier affichage seulement.</summary>
    public void Activate()
    {
        if (_activated)
            return;
        _activated = true;
        _model.CheckClaudeAsync().Forget();
        foreach (var agent in _model.Agents)
            agent.CheckAsync().Forget();
    }

    private static AgentAccountViewModel AgentOf(object sender) => (AgentAccountViewModel)((FrameworkElement)sender).DataContext;

    private async void OnConnectAgentClick(object sender, RoutedEventArgs e) => await AgentOf(sender).ConnectAsync();

    private void OnCancelAgentClick(object sender, RoutedEventArgs e) => AgentOf(sender).CancelConnect();

    private async void OnDisconnectAgentClick(object sender, RoutedEventArgs e) => await AgentOf(sender).DisconnectAsync();

    private async void OnConnectClaudeClick(object sender, RoutedEventArgs e) => await _model.ConnectClaudeAsync();

    private async void OnDisconnectClaudeClick(object sender, RoutedEventArgs e) => await _model.DisconnectClaudeAsync();

    private void OnCancelClaudeClick(object sender, RoutedEventArgs e) => _model.CancelClaudeConnect();

    private void OnOpenLoginPageClick(object sender, RoutedEventArgs e)
    {
        if (_model.LoginUrl is { } url)
            ShellLauncher.Open(url);
    }
}
