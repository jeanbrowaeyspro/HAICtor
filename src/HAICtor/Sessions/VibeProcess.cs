using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Acp;
using HAICtor.Dialogs;

namespace HAICtor.Sessions;

/// <summary>vibe-acp lancé sans fenêtre, avec son client ACP.</summary>
internal sealed class VibeProcess : AgentProcess
{
    /// <param name="vibeAcp">Chemin de vibe-acp.exe.</param>
    /// <param name="variables">Variables ajoutées à celles de HAICtor.</param>
    /// <param name="label">Nom de l'usage, pour le journal.</param>
    public VibeProcess(string vibeAcp, string workingDirectory, IReadOnlyDictionary<string, string> variables, string label)
        : base(vibeAcp, [], workingDirectory, Utf8(variables), label)
    {
        Client = new AcpClient(Connection);
        Connection.Start();
    }

    /// <summary>Accès à Vibe, fermé pendant son installation ou sa mise à jour.</summary>
    public static UpdateGate Gate { get; } = new();

    public AcpClient Client { get; }

    /// <summary>
    /// vibe-acp lancé le temps de <paramref name="action"/> (client initialisé), dans le dossier de données de HAICtor,
    /// puis arrêté. Attend la fin d'une mise à jour de Vibe.
    /// </summary>
    public static async Task<T> RunAsync<T>(string vibeAcp, string workingDirectory, string label, Func<AcpClient, Task<T>> action)
    {
        using var use = await Gate.EnterAsync();
        Directory.CreateDirectory(workingDirectory);
        using var vibe = new VibeProcess(vibeAcp, workingDirectory, new Dictionary<string, string>(), label);
        await vibe.Client.InitializeAsync("HAICtor", AboutContent.Version);
        return await action(vibe.Client);
    }

    /// <summary>Échanges ACP en UTF-8 quelle que soit la page de code de la console.</summary>
    private static Dictionary<string, string> Utf8(IReadOnlyDictionary<string, string> variables) =>
        new(variables) { ["PYTHONUTF8"] = "1", ["PYTHONIOENCODING"] = "utf-8" };
}
