using System.Diagnostics;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Codex;
using HAICtor.Dialogs;

namespace HAICtor.Sessions;

/// <summary>codex app-server lancé sans fenêtre, avec son client.</summary>
internal sealed class CodexProcess : AgentProcess
{
    /// <summary>La voix est encore une fonction expérimentale de Codex : activée pour ce seul processus.</summary>
    private static readonly string[] ServerArguments = ["app-server", "--enable", "realtime_conversation"];

    /// <param name="codex">Chemin de codex (codex.cmd de npm ou codex.exe).</param>
    /// <param name="variables">Variables ajoutées à celles de HAICtor.</param>
    /// <param name="label">Nom de l'usage, pour le journal.</param>
    public CodexProcess(string codex, string workingDirectory, IReadOnlyDictionary<string, string> variables, string label)
        : base(codex, ServerArguments, workingDirectory, variables, label)
    {
        Client = new CodexClient(Connection);
        Connection.Start();
    }

    /// <summary>Accès à Codex, fermé pendant son installation ou sa mise à jour.</summary>
    public static UpdateGate Gate { get; } = new();

    /// <summary>Dossier de travail des codex app-server lancés hors session, dans les données locales de HAICtor.</summary>
    public static string DataDirectory => Path.Combine(new Core.Storage.AppPaths().LocalDataDirectory, "codex");

    public CodexClient Client { get; }

    /// <summary>
    /// codex app-server lancé le temps de <paramref name="action"/> (client initialisé), dans le dossier de données de
    /// HAICtor, puis arrêté. Attend la fin d'une mise à jour de Codex.
    /// </summary>
    public static async Task<T> RunAsync<T>(string codex, string label, Func<CodexClient, Task<T>> action)
    {
        using var use = await Gate.EnterAsync();
        Directory.CreateDirectory(DataDirectory);
        using var process = new CodexProcess(codex, DataDirectory, new Dictionary<string, string>(), label);
        await process.Client.InitializeAsync("HAICtor", AboutContent.Version);
        return await action(process.Client);
    }

    /// <summary>
    /// Processus du Codex installé par npm, lancés par HAICtor ou non. L'application ChatGPT et l'extension de VS Code ont
    /// leur propre codex.exe, qui ne gêne pas sa mise à jour.
    /// </summary>
    public static IReadOnlyList<int> FindAll()
    {
        var ids = new List<int>();
        foreach (var process in Process.GetProcessesByName("codex"))
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName.Contains(@"\node_modules\@openai\", StringComparison.OrdinalIgnoreCase) == true)
                        ids.Add(process.Id);
                }
                catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Processus fini entre-temps, ou lancé par un autre compte.
                }
            }
        return ids;
    }
}
