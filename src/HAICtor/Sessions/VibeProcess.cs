using System.Diagnostics;
using System.Text;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Acp;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Dialogs;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>
/// vibe-acp lancé sans fenêtre, tout son arbre de processus dans un Job Object (tué à la fermeture ou au plantage de
/// HAICtor), avec son client ACP sur l'entrée et la sortie standard.
/// </summary>
internal sealed class VibeProcess : IDisposable
{
    private readonly Process _process;
    private readonly JobObject _job;
    private readonly string _label;
    private bool _disposed;

    /// <param name="vibeAcp">Chemin de vibe-acp.exe.</param>
    /// <param name="variables">Variables ajoutées à celles de HAICtor.</param>
    /// <param name="label">Nom de l'usage, pour le journal.</param>
    public VibeProcess(string vibeAcp, string workingDirectory, IReadOnlyDictionary<string, string> variables, string label)
    {
        _label = label;
        _process = new Process { StartInfo = StartInfo(vibeAcp, workingDirectory, variables), EnableRaisingEvents = true };
        _job = new JobObject();
        _process.Start();
        try
        {
            _job.AddProcess(_process);
            _process.Exited += (_, _) => Exited?.Invoke(this, EventArgs.Empty);
            DrainErrors(_process.StandardError).Forget();
            var connection = new RpcConnection(_process.StandardOutput, _process.StandardInput);
            connection.Closed += _ => Exited?.Invoke(this, EventArgs.Empty);
            Client = new AcpClient(connection);
            connection.Start();
        }
        catch
        {
            _process.Kill(entireProcessTree: true);
            _job.Dispose();
            _process.Dispose();
            throw;
        }
    }

    /// <summary>Accès à Vibe, fermé pendant son installation ou sa mise à jour.</summary>
    public static UpdateGate Gate { get; } = new();

    public AcpClient Client { get; }

    /// <summary>vibe-acp s'est arrêté ou sa sortie est fermée (fil quelconque, peut arriver deux fois).</summary>
    public event EventHandler? Exited;

    public long MemoryBytes => _job.IsDisposed ? 0 : _job.GetMemoryUsage().WorkingSetBytes;

    /// <summary>Identifiants des processus de vibe-acp.</summary>
    public IReadOnlyList<int> ProcessIds => _job.GetProcessIds();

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

    private static ProcessStartInfo StartInfo(string vibeAcp, string workingDirectory, IReadOnlyDictionary<string, string> variables)
    {
        var info = new ProcessStartInfo(vibeAcp)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        info.Environment["PATH"] = Core.Prerequisites.ExecutableLocator.RegistryPath();
        foreach (var (name, value) in variables)
            info.Environment[name] = value;
        // Échanges ACP en UTF-8 quelle que soit la page de code de la console.
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        return info;
    }

    /// <summary>Sortie d'erreur lue jusqu'au bout (un tampon plein bloquerait vibe-acp), dernière ligne au journal.</summary>
    private async Task DrainErrors(StreamReader errors)
    {
        string? last = null;
        try
        {
            while (await errors.ReadLineAsync() is { } line)
                if (line.Length > 0)
                    last = line;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
        }
        if (last is not null && !_disposed)
            Log.Info($"{_label} : vibe-acp arrêté ({last})");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Client.Dispose();
        _job.Terminate();
        _job.Dispose();
        _process.Dispose();
    }
}
