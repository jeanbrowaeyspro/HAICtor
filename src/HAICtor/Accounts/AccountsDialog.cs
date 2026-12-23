using HAICtor.Core.Accounts;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sessions;
using HAICtor.Core.Sync;
using HAICtor.Dialogs;

namespace HAICtor.Accounts;

/// <summary>Écran Connexions, ouvert au démarrage quand une connexion manque ou depuis le bandeau d'une session.</summary>
public static class AccountsDialog
{
    /// <summary>Connexion de Claude Code installé, avec les variables d'environnement de la session (null : celles de HAICtor).</summary>
    public static IClaudeAuth CreateClaudeAuth(IReadOnlyDictionary<string, string>? variables = null)
    {
        var tools = ExternalTools.Shared;
        return new ClaudeAuth(tools.Runner, tools.Claude, tools.PathVariable, variables);
    }

    /// <summary>Comptes des agents autres que Claude Code.</summary>
    public static IAgentAuth[] AgentAuths() => [new VibeAuth(), new CodexAuth()];

    /// <summary>
    /// Retient l'état lu de chaque compte pour le choix de l'agent des nouvelles sessions, et le transmet à
    /// <paramref name="accountRead"/> pour les agents autres que Claude Code. Un état illisible ne change rien pour eux.
    /// </summary>
    public static void Follow(AccountsViewModel model, Action<SessionProvider, bool> accountRead)
    {
        FollowClaude(model);
        foreach (var agent in model.Agents)
            agent.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(AgentAccountViewModel.IsConnected))
                    return;
                AgentAvailability.SetConnected(agent.Provider, agent.Connected);
                if (agent.Connected is { } connected)
                    accountRead(agent.Provider, connected);
            };
    }

    private static void FollowClaude(AccountsViewModel model) => model.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(AccountsViewModel.IsClaudeConnected))
            AgentAvailability.SetConnected(SessionProvider.Claude, model.ClaudeConnected);
    };

    /// <summary>
    /// Au démarrage : état des connexions des agents et de GitHub CLI lu sans fenêtre, puis écran Connexions si aucun agent
    /// n'est connecté ou si GitHub ne l'est pas.
    /// </summary>
    /// <param name="follow">Suivi des comptes lus (<see cref="Follow"/>), qui sert aussi pendant que l'écran est ouvert.</param>
    /// <param name="ready">Attendu avant de montrer l'écran : l'état des comptes, lui, est lu tout de suite.</param>
    /// <param name="canShow">Faux si la fenêtre principale n'est plus affichée au moment de proposer.</param>
    public static async Task CheckAtStartupAsync(ConfigSyncViewModel? sync, Func<bool> canShow, Action<AccountsViewModel> follow, Task ready)
    {
        using var model = new AccountsViewModel(CreateClaudeAuth(), sync, AgentAuths());
        follow(model);
        await Task.WhenAll(model.CheckAsync(), ready);
        // Relu après l'attente : une connexion a pu être faite entre-temps.
        if ((model.NeedsAccount || model.NeedsGitHub) && canShow())
            Show(model);
    }

    /// <summary>Connexion de Claude Code demandée par le bandeau d'une session ; vrai une fois connecté.</summary>
    public static bool ConnectClaude(IReadOnlyDictionary<string, string> variables)
    {
        using var model = new AccountsViewModel(CreateClaudeAuth(variables), null);
        if (!AgentAvailability.HasOwnClaudeAccount(variables))
            FollowClaude(model);
        model.ConnectClaudeAsync().Forget();
        Show(model, closeWhenClaudeConnected: true);
        model.CancelClaudeConnect();
        return model.IsClaudeConnected;
    }

    private static void Show(AccountsViewModel model, bool closeWhenClaudeConnected = false)
    {
        var dialog = new HaictorDialog(Localizer.Instance["Connections"], new AccountsView(model),
            [new DialogButton("Close", IsDefault: true, IsCancel: true)]);
        if (closeWhenClaudeConnected)
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AccountsViewModel.IsClaudeConnected) && model.IsClaudeConnected && dialog.IsVisible)
                    dialog.Close();
            };
        dialog.ShowModal();
    }
}
