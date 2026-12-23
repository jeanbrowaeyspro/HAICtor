using HAICtor.Core.Accounts;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Storage;
using HAICtor.Sessions;

namespace HAICtor.Accounts;

/// <summary>
/// Compte Mistral de Mistral Vibe : état et connexion par un vibe-acp lancé le temps de la demande, déconnexion par
/// "vibe logout".
/// </summary>
internal sealed class VibeAuth : IAgentAuth
{
    private static readonly TimeSpan LogoutTimeout = TimeSpan.FromSeconds(30);

    public SessionProvider Provider => SessionProvider.Mistral;

    public string AgentName => "Mistral Vibe";

    public string AccountName => "Mistral";

    public bool IsAvailable => ExternalTools.Shared.VibeAcp is not null;

    /// <summary>Dossier de travail des vibe-acp lancés hors session, dans les données locales de HAICtor.</summary>
    public static string WorkingDirectory => Path.Combine(new AppPaths().LocalDataDirectory, "vibe");

    public Task<bool?> GetStatusAsync() => RunAsync(client => client.AuthStatusAsync());

    public Task ConnectAsync(CancellationToken cancellation) => RunAsync(async client =>
    {
        var method = client.AuthMethods.Contains(VibeAgent.BrowserAuth) ? VibeAgent.BrowserAuth
            : client.AuthMethods.FirstOrDefault() ?? VibeAgent.BrowserAuth;
        await client.AuthenticateAsync(method, cancellation);
        return true;
    });

    /// <summary>
    /// Quota du forfait lu sans session de l'utilisateur : session Vibe ouverte dans le dossier de HAICtor le temps de
    /// la commande /usage, puis supprimée. Null si le compte n'est pas connecté ou si la réponse ne se lit pas.
    /// </summary>
    public static Task<VibePlanUsage?> GetPlanUsageAsync() => RunAsync<VibePlanUsage?>(async client =>
    {
        if (await client.AuthStatusAsync() != true)
            return null;
        var agent = new VibeAgent(client, WorkingDirectory, action => action());
        await agent.OpenAsync(null, Dialogs.AboutContent.Version);
        try
        {
            return await agent.RefreshPlanUsageAsync();
        }
        finally
        {
            if (agent.SessionId is { } id)
                await client.DeleteSessionAsync(id);
        }
    });

    public async Task DisconnectAsync()
    {
        var tools = ExternalTools.Shared;
        var vibe = tools.Vibe ?? throw NotInstalled();
        using var use = await VibeProcess.Gate.EnterAsync();
        var result = await tools.Runner.RunAsync(tools.Locator.Request(vibe, "logout", LogoutTimeout));
        if (!result.Succeeded)
            throw new InvalidOperationException(result.Output.Trim());
    }

    private static Task<T> RunAsync<T>(Func<AcpClient, Task<T>> action) =>
        VibeProcess.RunAsync(Executable(), WorkingDirectory, "Connexion Mistral", action);

    private static string Executable() => ExternalTools.Shared.VibeAcp ?? throw NotInstalled();

    private static InvalidOperationException NotInstalled() =>
        new(Core.Localization.Localizer.Instance.Format("{0} is not installed.", "Mistral Vibe"));
}
