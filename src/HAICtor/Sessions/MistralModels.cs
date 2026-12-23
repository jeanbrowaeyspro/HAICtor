using HAICtor.Accounts;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Sessions;

namespace HAICtor.Sessions;

/// <summary>
/// Liste des modèles Mistral lue au démarrage de HAICtor : vibe-acp lancé en arrière-plan le temps d'une session
/// ouverte dans le dossier de données de HAICtor (seule réponse qui donne les modèles), supprimée aussitôt, puis arrêté.
/// Vibe absent, compte non connecté ou échec : aucun modèle Mistral, rien d'affiché.
/// </summary>
internal static class MistralModels
{
    /// <summary>Lit la liste et la donne à <see cref="ModelCatalog"/> sur le fil de l'appelant.</summary>
    public static async Task ReadAsync()
    {
        if (ExternalTools.Shared.VibeAcp is not { } executable)
            return;
        IReadOnlyList<AcpChoice> models;
        try
        {
            models = await Task.Run(() => VibeProcess.RunAsync(executable, VibeAuth.WorkingDirectory, "Liste des modèles Mistral",
                async client =>
                {
                    var session = await client.NewSessionAsync(VibeAuth.WorkingDirectory);
                    await client.DeleteSessionAsync(session.SessionId);
                    return session.Option(VibeAgent.ModelConfigId)?.Choices ?? [];
                }));
        }
        catch (Exception exception) when (exception is RpcException or IOException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Log.Info($"Liste des modèles Mistral non lue ({exception.Message})");
            return;
        }
        Log.Info($"Modèles Mistral : {string.Join(", ", models.Select(model => model.Value))}");
        ModelCatalog.SetMistral(models);
    }
}
