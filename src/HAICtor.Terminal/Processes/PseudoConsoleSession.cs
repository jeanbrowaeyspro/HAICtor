using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using HAICtor.Terminal.Native;
using Microsoft.Win32.SafeHandles;

namespace HAICtor.Terminal.Processes;

/// <summary>
/// Commande exécutée dans une pseudo-console Windows (ConPTY), avec tout son arbre de processus dans un Job Object.
/// Abonner les événements avant d'appeler <see cref="Start"/>. <see cref="Dispose"/> tue tous les processus de la session.
/// </summary>
public sealed class PseudoConsoleSession : ITerminalConnection, IDisposable
{
    private const int ReadBufferSize = 16 * 1024;
    private const int StillActive = 259;
    private static readonly TimeSpan ReaderWait = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly object _writeGate = new();
    private SafePseudoConsoleHandle? _console;
    private SafeProcessHandle? _process;
    private FileStream? _input;
    private ProcessWaitHandle? _exitHandle;
    private RegisteredWaitHandle? _exitWait;
    private Thread? _reader;
    private int _exitRaised;
    private bool _disposed;

    public PseudoConsoleSession(TerminalLaunchSpec spec)
    {
        Spec = spec;
        Job = new JobObject();
    }

    public TerminalLaunchSpec Spec { get; }

    /// <summary>Job Object qui contient le processus lancé et tous ses descendants.</summary>
    public JobObject Job { get; }

    /// <summary>Identifiant du processus principal, 0 avant le lancement.</summary>
    public int ProcessId { get; private set; }

    /// <summary>Code de sortie du processus principal, null tant qu'il tourne.</summary>
    public int? ExitCode { get; private set; }

    public bool IsRunning => _process is not null && Volatile.Read(ref _exitRaised) == 0;

    /// <inheritdoc />
    public event Action<string>? OutputReceived;

    /// <summary>Fin de session (processus terminé ou session fermée), levée une fois toute la sortie transmise.</summary>
    public event EventHandler<int>? Exited;

    /// <summary>Lance la commande dans une pseudo-console de la taille donnée.</summary>
    public void Start(int columns, int rows)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process is not null)
            {
                throw new InvalidOperationException("La session est déjà lancée.");
            }

            // Sinon CreateProcess échoue sans dire pourquoi (dossier d'un projet repris d'un autre poste, renommé, supprimé).
            if (Spec.WorkingDirectory is { } folder && !Directory.Exists(folder))
            {
                throw new DirectoryNotFoundException($"Le dossier de lancement n'existe pas : {folder}");
            }

            CreatePipe(out var inputRead, out var inputWrite);
            CreatePipe(out var outputRead, out var outputWrite);
            FileStream? output = null;
            try
            {
                var result = NativeMethods.CreatePseudoConsole(new NativeMethods.Coord(columns, rows), inputRead, outputWrite, 0, out var console);
                Marshal.ThrowExceptionForHR(result);
                _console = new SafePseudoConsoleHandle(console);
                _input = new FileStream(inputWrite, FileAccess.Write, 1);
                output = new FileStream(outputRead, FileAccess.Read, 1);

                var environment = Spec.BuildEnvironment();
                var information = CreateProcess(CommandLine.Build(Spec, environment), environment, Spec.WorkingDirectory, console);
                _process = new SafeProcessHandle(information.hProcess, true);
                ProcessId = information.dwProcessId;
                try
                {
                    Job.AddProcess(information.hProcess);
                }
                catch
                {
                    NativeMethods.TerminateProcess(information.hProcess, 1);
                    NativeMethods.CloseHandle(information.hThread);
                    throw;
                }

                NativeMethods.ResumeThread(information.hThread);
                NativeMethods.CloseHandle(information.hThread);
            }
            catch
            {
                output?.Dispose();
                outputRead.Dispose();
                inputWrite.Dispose();
                // Session inutilisable (Job Object fermé) : elle ne passe jamais pour lancée.
                _disposed = true;
                Stop();
                Release(TakeConsole());
                _process = null;
                throw;
            }
            finally
            {
                inputRead.Dispose();
                outputWrite.Dispose();
            }

            _reader = new Thread(() => ReadLoop(output!)) { IsBackground = true, Name = "HAICtor.Terminal - lecture ConPTY" };
            _reader.Start();
            _exitHandle = new ProcessWaitHandle(_process);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitHandle, OnProcessExited, null, Timeout.Infinite, true);
        }
    }

    /// <inheritdoc />
    public void Write(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (_writeGate)
        {
            var input = _input;
            if (input is null)
            {
                return;
            }

            try
            {
                input.Write(bytes);
                input.Flush();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // Processus terminé : l'entrée n'a plus de destinataire.
            }
        }
    }

    /// <inheritdoc />
    public void Resize(int columns, int rows)
    {
        lock (_gate)
        {
            if (_console is { IsClosed: false } console && columns > 0 && rows > 0)
            {
                NativeMethods.ResizePseudoConsole(console.DangerousGetHandle(), new NativeMethods.Coord(columns, rows));
            }
        }
    }

    /// <summary>Mémoire consommée par tous les processus de la session.</summary>
    public MemoryUsage GetMemoryUsage() => Job.GetMemoryUsage();

    /// <summary>Vide la mémoire physique de tous les processus de la session (<see cref="JobObject.TrimWorkingSet"/>).</summary>
    public int TrimMemory() => Job.IsDisposed ? 0 : Job.TrimWorkingSet();

    /// <summary>
    /// Ferme la session : tous ses processus sont tués tout de suite. La fermeture de la pseudo-console, qui attend que
    /// sa sortie soit lue, et la libération des handles se font en arrière-plan, sans bloquer l'appelant (interface).
    /// </summary>
    public void Dispose()
    {
        SafePseudoConsoleHandle? console;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _exitWait?.Unregister(null);
            ExitCode ??= ReadExitCode();
            Stop();
            console = TakeConsole();
        }

        Task.Run(() => Release(console));
    }

    /// <summary>Retire la pseudo-console sous le verrou, pour la fermer hors du verrou.</summary>
    private SafePseudoConsoleHandle? TakeConsole()
    {
        var console = _console;
        _console = null;
        return console;
    }

    /// <summary>Arrêt immédiat : processus tués, entrée fermée.</summary>
    private void Stop()
    {
        Job.Terminate();
        lock (_writeGate)
        {
            _input?.Dispose();
            _input = null;
        }
    }

    /// <summary>Fermeture de la pseudo-console, fin de la lecture, puis libération des handles.</summary>
    private void Release(SafePseudoConsoleHandle? console)
    {
        console?.Dispose();
        _reader?.Join(ReaderWait);
        Job.Dispose();
        _exitHandle?.Dispose();
        _process?.Dispose();
    }

    private void OnProcessExited(object? state, bool timedOut)
    {
        SafePseudoConsoleHandle? console;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            ExitCode = ReadExitCode();
            Job.Terminate();
            console = TakeConsole();
        }

        console?.Dispose();
    }

    private int ReadExitCode()
        => _process is { IsClosed: false } process
           && NativeMethods.GetExitCodeProcess(process, out var code)
           && code != StillActive
            ? code
            : -1;

    private void ReadLoop(FileStream output)
    {
        var decoder = new UTF8Encoding(false).GetDecoder();
        var bytes = new byte[ReadBufferSize];
        var chars = new char[ReadBufferSize + 1];
        try
        {
            int count;
            while ((count = output.Read(bytes, 0, bytes.Length)) > 0)
            {
                var charCount = decoder.GetChars(bytes, 0, count, chars, 0);
                if (charCount > 0)
                {
                    OutputReceived?.Invoke(new string(chars, 0, charCount));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // Fin de la pseudo-console.
        }
        finally
        {
            output.Dispose();
            if (Interlocked.Exchange(ref _exitRaised, 1) == 0)
            {
                Exited?.Invoke(this, ExitCode ?? -1);
            }
        }
    }

    private static void CreatePipe(out SafeFileHandle read, out SafeFileHandle write)
    {
        if (!NativeMethods.CreatePipe(out read, out write, IntPtr.Zero, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static NativeMethods.ProcessInformation CreateProcess(
        string commandLine,
        IReadOnlyDictionary<string, string> environment,
        string? workingDirectory,
        IntPtr console)
    {
        var size = IntPtr.Zero;
        NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        var environmentBlock = Marshal.StringToHGlobalUni(string.Concat(environment.Select(pair => $"{pair.Key}={pair.Value}\0")));
        try
        {
            if (!NativeMethods.InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                if (!NativeMethods.UpdateProcThreadAttribute(attributes, 0, NativeMethods.ProcThreadAttributePseudoConsole, console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                // Sans STARTF_USESTDHANDLES, un parent aux sorties redirigées les ferait hériter à la place de la pseudo-console.
                var startup = new NativeMethods.StartupInfoEx
                {
                    StartupInfo = { cb = Marshal.SizeOf<NativeMethods.StartupInfoEx>(), dwFlags = NativeMethods.StartfUseStdHandles },
                    lpAttributeList = attributes,
                };
                if (!NativeMethods.CreateProcess(
                        null,
                        (commandLine + '\0').ToCharArray(),
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        NativeMethods.ExtendedStartupInfoPresent | NativeMethods.CreateUnicodeEnvironment | NativeMethods.CreateSuspended,
                        environmentBlock,
                        workingDirectory,
                        ref startup,
                        out var information))
                {
                    var error = Marshal.GetLastWin32Error();
                    throw new Win32Exception(error, $"Lancement impossible ({new Win32Exception(error).Message}) : {commandLine}");
                }

                return information;
            }
            finally
            {
                NativeMethods.DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(environmentBlock);
            Marshal.FreeHGlobal(attributes);
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process)
        {
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), false);
        }
    }
}
