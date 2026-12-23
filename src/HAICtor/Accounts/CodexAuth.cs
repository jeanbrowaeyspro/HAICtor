using HAICtor.Core.Accounts;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Codex;
using HAICtor.Sessions;

namespace HAICtor.Accounts;

/// <summary>Compte ChatGPT de Codex : état, connexion et déconnexion par un codex app-server lancé le temps de la demande.</summary>
internal sealed class CodexAuth : IAgentAuth
{
    public SessionProvider Provider => SessionProvider.Codex;

    public string AgentName => "Codex";

    public string AccountName => "ChatGPT";

    public bool IsAvailable => ExternalTools.Shared.Codex is not null;

    public Task<bool?> GetStatusAsync() => RunAsync<bool?>(async client => await client.GetAccountAsync() is not null);

    public Task ConnectAsync(CancellationToken cancellation) => RunAsync(async client =>
    {
        await client.LoginAsync(page => ShellLauncher.Open(page), cancellation);
        return true;
    });

    public Task DisconnectAsync() => RunAsync(async client =>
    {
        await client.LogoutAsync();
        return true;
    });

    private static Task<T> RunAsync<T>(Func<CodexClient, Task<T>> action) =>
        CodexProcess.RunAsync(ExternalTools.Shared.Codex ?? throw new InvalidOperationException(
            Localizer.Instance.Format("{0} is not installed.", "Codex")), "Connexion ChatGPT", action);
}
