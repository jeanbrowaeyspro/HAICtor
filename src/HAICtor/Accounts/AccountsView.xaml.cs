using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Accounts;
using HAICtor.Core.Diagnostics;
using HAICtor.Sync;

namespace HAICtor.Accounts;

/// <summary>Écran Connexions : compte Claude de Claude Code, compte Mistral de Mistral Vibe et compte GitHub de GitHub CLI.</summary>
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
        _model.Mistral?.CheckAsync().Forget();
    }

    private async void OnConnectMistralClick(object sender, RoutedEventArgs e) => await _model.Mistral!.ConnectAsync();

    private void OnCancelMistralClick(object sender, RoutedEventArgs e) => _model.Mistral!.CancelConnect();

    private async void OnDisconnectMistralClick(object sender, RoutedEventArgs e) => await _model.Mistral!.DisconnectAsync();

    private async void OnConnectClaudeClick(object sender, RoutedEventArgs e) => await _model.ConnectClaudeAsync();

    private void OnCancelClaudeClick(object sender, RoutedEventArgs e) => _model.CancelClaudeConnect();

    private void OnOpenLoginPageClick(object sender, RoutedEventArgs e)
    {
        if (_model.LoginUrl is { } url)
            ShellLauncher.Open(url);
    }
}
