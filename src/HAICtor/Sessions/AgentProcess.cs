using System.Diagnostics;
using System.Text;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>
/// Agent lancé sans fenêtre, tout son arbre de processus dans un Job Object (tué à la fermeture ou au plantage de
/// HAICtor), avec sa liaison JSON-RPC sur l'entrée et la sortie standard.
/// </summary>
internal abstract class AgentProcess : IDisposable
{
    private readonly Process _process;
    private readonly JobObject _job;
    private readonly string _label;
    private readonly string _program;
    private bool _disposed;

    /// <param name="executable">Chemin du programme de l'agent.</param>
    /// <param name="variables">Variables ajoutées à celles de HAICtor.</param>
    /// <param name="label">Nom de l'usage, pour le journal.</param>
    protected AgentProcess(string executable, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string> variables, string label)
    {
        _label = label;
        _program = Path.GetFileNameWithoutExtension(executable);
        _process = new Process { StartInfo = StartInfo(executable, arguments, workingDirectory, variables), EnableRaisingEvents = true };
        _job = new JobObject();
        _process.Start();
        try
        {
            _job.AddProcess(_process);
            _process.Exited += (_, _) => Exited?.Invoke(this, EventArgs.Empty);
            DrainErrors(_process.StandardError).Forget();
            Connection = new RpcConnection(_process.StandardOutput, _process.StandardInput);
            Connection.Closed += _ => Exited?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            _process.Kill(entireProcessTree: true);
            _job.Dispose();
            _process.Dispose();
            throw;
        }
    }

    /// <summary>Liaison avec l'agent ; sa lecture est lancée par la classe dérivée, une fois son client branché.</summary>
    protected RpcConnection Connection { get; }

    /// <summary>L'agent s'est arrêté ou sa sortie est fermée (fil quelconque, peut arriver deux fois).</summary>
    public event EventHandler? Exited;

    public long MemoryBytes => _job.IsDisposed ? 0 : _job.GetMemoryUsage().WorkingSetBytes;

    /// <summary>Identifiants des processus de l'agent.</summary>
    public IReadOnlyList<int> ProcessIds => _job.GetProcessIds();

    private static ProcessStartInfo StartInfo(string executable, IEnumerable<string> arguments, string workingDirectory,
        IReadOnlyDictionary<string, string> variables)
    {
        var info = new ProcessStartInfo(executable, arguments)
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
        info.Environment["PATH"] = ExecutableLocator.RegistryPath();
        foreach (var (name, value) in variables)
            info.Environment[name] = value;
        return info;
    }

    /// <summary>Sortie d'erreur lue jusqu'au bout (un tampon plein bloquerait l'agent), dernière ligne au journal.</summary>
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
            Log.Info($"{_label} : {_program} arrêté ({last})");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Connection.Dispose();
        _job.Terminate();
        _job.Dispose();
        _process.Dispose();
    }
}
