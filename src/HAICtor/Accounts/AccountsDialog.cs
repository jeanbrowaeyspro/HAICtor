using HAICtor.Core.Accounts;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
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
    /// Au démarrage : état des connexions de Claude Code et de GitHub CLI lu sans fenêtre, puis écran Connexions si
    /// l'une manque ou a expiré.
    /// </summary>
    /// <param name="canShow">Faux si la fenêtre principale n'est plus affichée au moment de proposer.</param>
    public static async Task CheckAtStartupAsync(ConfigSyncViewModel? sync, Func<bool> canShow, IClaudeAuth? claude = null)
    {
        using var model = new AccountsViewModel(claude ?? CreateClaudeAuth(), sync, AgentAuths());
        if (await model.CheckAsync() && canShow())
            Show(model);
    }

    /// <summary>Connexion de Claude Code demandée par le bandeau d'une session ; vrai une fois connecté.</summary>
    public static bool ConnectClaude(IReadOnlyDictionary<string, string> variables)
    {
        using var model = new AccountsViewModel(CreateClaudeAuth(variables), null);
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
