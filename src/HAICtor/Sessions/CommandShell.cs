using System.ComponentModel;
using HAICtor.Core.Prerequisites;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>
/// Terminal de commandes d'une session (onglet "Terminal") : un shell lancé à la demande dans le dossier de la
/// session, au premier affichage de l'onglet ou au premier envoi de commande, jamais au lancement de la session.
/// Ses processus sont dans le Job Object de sa pseudo-console, arrêté avec la session (<see cref="Dispose"/>).
/// </summary>
internal sealed class CommandShell : IDisposable
{
    private const int DefaultColumns = 80;
    private const int DefaultRows = 24;

    private readonly Func<TerminalLaunchSpec> _createSpec;
    private TerminalLaunchSpec? _spec;
    private TerminalPalette _palette;
    private PseudoConsoleSession? _connection;
    private bool _disposed;

    /// <param name="createSpec">Commande du shell, cherchée au premier lancement seulement.</param>
    public CommandShell(Func<TerminalLaunchSpec> createSpec, TerminalPalette palette)
    {
        _createSpec = createSpec;
        _palette = palette;
    }

    /// <summary>
    /// Shell de la session : PowerShell 7 (pwsh) s'il est installé, sinon Windows PowerShell, avec les variables de
    /// l'environnement de la session.
    /// </summary>
    public static TerminalLaunchSpec DefaultSpec(string workingDirectory, IReadOnlyDictionary<string, string>? variables = null)
    {
        var program = ExternalTools.Shared.Locator.Find("pwsh.exe") ?? "powershell.exe";
        return new TerminalLaunchSpec(program, ["-NoLogo"], workingDirectory,
            variables?.ToDictionary(pair => pair.Key, pair => (string?)pair.Value));
    }

    /// <summary>Terminal du shell ; null tant que le shell n'a jamais été lancé, nouveau à chaque lancement.</summary>
    public TerminalControl? Terminal { get; private set; }

    /// <summary>Pseudo-console du shell en cours ou arrêté ; null avant le premier lancement.</summary>
    public PseudoConsoleSession? Connection => _connection;

    public bool IsRunning => _connection?.IsRunning == true;

    /// <summary>Le shell s'est arrêté (exit) : le volet propose d'en ouvrir un nouveau.</summary>
    public bool HasStopped => _connection is not null && !IsRunning;

    /// <summary>Message du dernier lancement manqué, null s'il a réussi.</summary>
    public string? StartError { get; private set; }

    /// <summary>Lancement, arrêt ou échec du shell (levé sur le fil de l'interface).</summary>
    public event EventHandler? StateChanged;

    public TerminalPalette Palette
    {
        get => _palette;
        set
        {
            _palette = value;
            if (Terminal is not null)
                Terminal.Palette = value;
        }
    }

    /// <summary>Mémoire vive utilisée par les processus du shell.</summary>
    public long MemoryBytes => _connection?.GetMemoryUsage().WorkingSetBytes ?? 0;

    /// <summary>Identifiants des processus du shell.</summary>
    public IReadOnlyList<int> ProcessIds => _connection?.Job.GetProcessIds() ?? [];

    /// <summary>Vide la mémoire physique des processus du shell.</summary>
    public int TrimMemory() => _connection?.TrimMemory() ?? 0;

    /// <summary>Lance le shell s'il ne tourne pas ; false si le lancement a échoué (<see cref="StartError"/>).</summary>
    public bool EnsureStarted()
    {
        if (_disposed)
            return false;
        if (IsRunning)
            return true;
        StopProcess();
        // Le terminal n'est pas encore affiché (grille d'une seule cellule) : le shell démarre à la taille du
        // précédent ou à une taille courante, puis suit celle du volet dès son affichage.
        var (columns, rows) = Terminal is { Columns: > 1 } previous ? (previous.Columns, previous.Rows) : (DefaultColumns, DefaultRows);
        var terminal = new TerminalControl { Palette = _palette };
        terminal.Emulator.Resize(columns, rows);
        var connection = new PseudoConsoleSession(_spec ??= _createSpec());
        connection.Exited += (_, _) => terminal.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && _connection == connection)
                StateChanged?.Invoke(this, EventArgs.Empty);
        });
        terminal.Attach(connection);
        try
        {
            connection.Start(terminal.Columns, terminal.Rows);
            _connection = connection;
            Terminal = terminal;
            StartError = null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            terminal.Detach();
            connection.Dispose();
            StartError = exception.Message;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
        return StartError is null;
    }

    /// <summary>Exécute une commande : le shell est lancé au besoin, la commande tapée puis validée.</summary>
    public Task RunAsync(string command) =>
        EnsureStarted() ? Terminal!.SendTextAsync(command, submit: true) : Task.CompletedTask;

    /// <summary>Arrête le programme et tous ses processus ; il peut être relancé par <see cref="EnsureStarted"/>.</summary>
    public void Stop()
    {
        if (_connection is null)
            return;
        StopProcess();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Arrête le shell et tous ses processus.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopProcess();
    }

    private void StopProcess()
    {
        Terminal?.Detach();
        _connection?.Dispose();
        _connection = null;
    }
}
