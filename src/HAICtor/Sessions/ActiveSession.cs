using System.Text;
using System.Windows.Threading;
using HAICtor.Chat;
using HAICtor.Core.Accounts;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Compaction;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;
using HAICtor.Core.Memory;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Emulation;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>
/// Session HAICtor en cours : Claude Code dans une pseudo-console (tout son arbre de processus dans un Job Object)
/// et le contrôle de terminal qui l'affiche, gardé en mémoire tant que la session tourne, avec ses choix
/// (mode de permission, modèle, effort) et son contexte pour la barre de session.
/// </summary>
internal sealed class ActiveSession : IRunningSession, ISessionConsole, IPermissionResponder
{
    /// <summary>Durée après le lancement pendant laquelle le message de connexion est cherché dans le terminal.</summary>
    private static readonly TimeSpan LoginPromptWindow = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Durée au-delà de laquelle un menu sans pointeur resté seul à l'écran est un écart de format, pas une image
    /// passagère (écran en cours de redessin).
    /// </summary>
    private static readonly TimeSpan PointerlessMenuDelay = TimeSpan.FromSeconds(2);

    private readonly StartupScreen _startup = new();
    private bool _disposed;
    private int _screenReadPending;

    /// <param name="workingDirectory">Dossier de travail de Claude Code, dont les modifications sont affichées.</param>
    /// <param name="options">Choix passés à Claude Code au lancement.</param>
    /// <param name="projectsRoot">Dossier projects de Claude Code, où se trouve la mémoire du projet.</param>
    /// <param name="createShellSpec">Shell du terminal de commandes ; par défaut PowerShell dans le dossier de travail.</param>
    /// <param name="decisions">Réponses données dans le chat aux demandes d'autorisation, montrées dans le fil.</param>
    public ActiveSession(Session session, TerminalLaunchSpec spec, TerminalPalette palette, string workingDirectory,
        SessionOptions? options = null, string? projectsRoot = null, Func<TerminalLaunchSpec>? createShellSpec = null,
        PastedImageFolder? pastedImages = null, PermissionDecisionLog? decisions = null)
    {
        Shell = new CommandShell(createShellSpec ?? (() => CommandShell.DefaultSpec(workingDirectory)), palette);
        Session = session;
        Terminal = new TerminalControl { Palette = palette };
        Connection = new PseudoConsoleSession(spec);
        Connection.Exited += (_, _) => Terminal.Dispatcher.BeginInvoke(() => Raise(Exited));
        Terminal.Emulator.BracketedPasteChanged += () => Terminal.Dispatcher.BeginInvoke(() => Raise(InputReadyChanged));
        // Après le terminal : la sortie est déjà dans l'émulateur quand l'écran est relu.
        Terminal.Attach(Connection);
        Connection.OutputReceived += OnOutputReceived;
        Terminal.SelectionMenu = Panels.TerminalPanel.CreateSelectionMenu(Terminal);
        Terminal.RunSelectionRequested += (_, text) => RunInShellAsync(text).Forget();
        Controls = new SessionControls(this, options ?? new SessionOptions());
        Changes = new DiffViewModel(workingDirectory, text => Terminal.SendTextAsync(text, submit: true));
        Memory = new MemoryViewModel(MemoryScope.ForProject(workingDirectory, projectsRoot ?? TranscriptLocator.ProjectsRoot()),
            ShellLauncher.Open);
        Files = new Core.Preview.FilesViewModel(workingDirectory, ShellLauncher.Open);
        Chat = new ChatViewModel(this, this, pastedImages, decisions: decisions);
        Chat.Input.Controls = Controls;
        View = new SessionView(Chat, Terminal, RunInShellAsync);
    }

    public Session Session { get; }

    public TerminalControl Terminal { get; }

    /// <summary>Chat de la session, affiché par défaut à la place du terminal.</summary>
    public ChatViewModel Chat { get; }

    /// <summary>Zone centrale de la session : chat et terminal de secours.</summary>
    public SessionView View { get; }

    /// <summary>Réponse donnée dans le chat, écrite pour HAICtor.Relay ; rien une fois la session arrêtée.</summary>
    public void Answer(RelayPermission request, PermissionAnswer answer)
    {
        if (!_disposed)
            Relay?.Permissions.Answer(request, answer);
    }

    /// <summary>Demande rendue au terminal : Claude Code y pose sa question.</summary>
    public void Release(RelayPermission request)
    {
        if (!_disposed)
            Relay?.Permissions.Release(request);
    }

    /// <summary>Pause demandée ou retirée dans le chat, lue par HAICtor.Relay à chaque hook d'outil.</summary>
    public void Pause(bool requested)
    {
        if (!_disposed || !requested)
            Relay?.Permissions.Pause(requested);
    }

    /// <summary>Modifications non commitées du dossier de la session (onglet "Modifications").</summary>
    public DiffViewModel Changes { get; }

    /// <summary>CLAUDE.md et mémoire du projet de la session (onglet "Mémoire").</summary>
    public MemoryViewModel Memory { get; }

    /// <summary>Fichiers du projet de la session et leur aperçu (onglet "Fichiers").</summary>
    public Core.Preview.FilesViewModel Files { get; }

    public PseudoConsoleSession Connection { get; }

    public SessionControls Controls { get; }

    /// <summary>Texte envoyé à Claude Code ; rien une fois la session arrêtée.</summary>
    public Task SendTextAsync(string text, bool submit)
    {
        if (_disposed)
            return Task.CompletedTask;
        if (submit)
            PromptSent?.Invoke(this, EventArgs.Empty);
        return Terminal.SendTextAsync(text, submit);
    }

    /// <summary>
    /// Commande de Claude Code validée sans passer pour un message (<see cref="PromptSent"/> non levé) : un
    /// rechargement ne montre pas la session au travail et ne cache pas sa suggestion.
    /// </summary>
    public Task SendQuietCommandAsync(string command) =>
        _disposed ? Task.CompletedTask : Terminal.SendTextAsync(command, submit: true);

    /// <summary>Rechargement des plugins et des skills en attente pour la session.</summary>
    public PluginReload PluginReload { get; } = new();

    /// <summary>Dossier de config de Claude Code de la session (plugins installés).</summary>
    public string? ConfigDirectory { get; set; }

    /// <summary>Historique de la session repris par les Claude Code invisibles (question rapide, résumé de fin de tour) ; null tant qu'il n'existe pas.</summary>
    public Func<CompactionSource?> Source { get; set; } = () => null;

    /// <summary>Texte des lignes affichées par le terminal de Claude Code.</summary>
    public string ScreenText()
    {
        var text = new StringBuilder();
        foreach (var row in ScreenRows())
            text.AppendLine(row.Text);
        return text.ToString();
    }

    /// <summary>Lignes affichées par l'émulateur, relues d'un seul bloc sous son verrou.</summary>
    private List<ScreenRow> ScreenRows()
    {
        var emulator = Terminal.Emulator;
        lock (emulator.SyncRoot)
            return Enumerable.Range(emulator.ScrollbackCount, emulator.Rows).Select(index => Row(emulator.GetLine(index))).ToList();
    }

    /// <summary>Un message validé part vers Claude Code (levé sur le fil de l'interface, avant l'envoi).</summary>
    public event EventHandler? PromptSent;

    /// <summary>Le processus de la session s'est arrêté de lui-même (levé sur le fil de l'interface).</summary>
    public event EventHandler? Exited;

    /// <summary>
    /// Claude Code lit le clavier : son invite active le collage encadré (mode 2004) dès qu'elle écoute la saisie.
    /// Avant, un texte tapé dans le terminal est perdu.
    /// </summary>
    public bool IsInputReady => Terminal.Emulator.BracketedPaste;

    /// <summary><see cref="IsInputReady"/> a changé (levé sur le fil de l'interface).</summary>
    public event EventHandler? InputReadyChanged;

    /// <summary>Lance le processus à la taille actuelle du terminal.</summary>
    public void Start()
    {
        Connection.Start(Terminal.Columns, Terminal.Rows);
        _ = Task.Delay(LoginPromptWindow).ContinueWith(_ => LoginPrompt.Stop(), TaskScheduler.Default);
        _ = Task.Delay(StartupScreen.Delay).ContinueWith(_ => Terminal.Dispatcher.BeginInvoke(CheckStartupScreen), TaskScheduler.Default);
    }

    /// <summary>
    /// Écran resté inconnu après <see cref="StartupScreen.Delay"/> : compté comme question posée dans le terminal,
    /// signalé comme écart de format, et son texte écrit dans le journal (profil de l'utilisateur masqué) pour que
    /// HAICtor apprenne à le lire.
    /// </summary>
    private void CheckStartupScreen()
    {
        if (_disposed)
            return;
        var text = ScreenText();
        if (!_startup.Expire(Screen, text.Trim().Length > 0))
            return;
        FormatDrift.Shared.Report(FunctionFamily.Questions, "écran de démarrage sans saisie ni menu lisible");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Log.Warning("Écran de démarrage non reconnu, compté comme question posée dans le terminal :" + Environment.NewLine
            + text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase).TrimEnd());
        Screen = _startup.Apply(Screen);
        ScreenChanged?.Invoke(this, Screen);
    }

    /// <summary>
    /// Message "Not logged in" ou "Login expired" cherché dans le terminal au démarrage seulement, avant toute
    /// réponse : la conversation peut ensuite citer ces textes.
    /// </summary>
    public LoginPrompt LoginPrompt { get; } = new();

    /// <summary>Terminal de commandes de la session (onglet "Terminal"), lancé à la demande.</summary>
    public CommandShell Shell { get; }

    /// <summary>Une commande part vers le terminal de commandes : l'onglet "Terminal" doit s'afficher.</summary>
    public event EventHandler? ShellRequested;

    /// <summary>
    /// Exécute une commande (texte sélectionné dans le terminal de Claude, bouton Exécuter d'un bloc de code du chat)
    /// dans le terminal de commandes.
    /// </summary>
    public Task RunInShellAsync(string command)
    {
        if (_disposed)
            return Task.CompletedTask;
        ShellRequested?.Invoke(this, EventArgs.Empty);
        return Shell.RunAsync(command);
    }

    /// <summary>Mémoire vive utilisée par tous les processus de la session, terminal de commandes compris.</summary>
    public long MemoryBytes => Connection.GetMemoryUsage().WorkingSetBytes + Shell.MemoryBytes;

    /// <summary>Identifiants de tous les processus de la session, terminal de commandes compris.</summary>
    public IReadOnlyList<int> ProcessIds => [.. Connection.Job.GetProcessIds(), .. Shell.ProcessIds];

    /// <summary>Vide la mémoire physique de tous les processus de la session, terminal de commandes compris.</summary>
    public int TrimMemory() => Connection.TrimMemory() + Shell.TrimMemory();

    /// <summary>Valeur de <see cref="IdleSince"/> lors du dernier vidage mémoire : une seule fois par période d'inactivité.</summary>
    public DateTimeOffset? TrimmedForIdleSince { get; set; }

    /// <summary>Suivi du fichier .jsonl de la session, arrêté avec elle.</summary>
    public TranscriptMonitor? Transcript { get; private set; }

    /// <summary>Dernier état lu dans le fichier .jsonl, null avant la première lecture.</summary>
    public TranscriptSnapshot? LastTranscript { get; set; }

    /// <summary>Lance le suivi du fichier .jsonl de la session, à la place du précédent (nouveau fichier après un /clear).</summary>
    public void WatchTranscript(TranscriptMonitor monitor)
    {
        Transcript?.Dispose();
        Transcript = monitor;
        monitor.Start();
    }

    /// <summary>Suivi des fichiers écrits par HAICtor.Relay pour la session (hooks, barre d'état), arrêté avec elle.</summary>
    public RelayMonitor? Relay { get; private set; }

    /// <summary>Session inactive sans interruption depuis cette heure (mise en veille) ; null tant qu'elle ne l'est pas.</summary>
    public DateTimeOffset? IdleSince { get; set; }

    /// <summary>Activité de la session : hooks, barre d'état et fichier .jsonl lus jusqu'ici.</summary>
    public SessionActivity Activity { get; set; } = new();

    /// <summary>Lance le suivi des fichiers du relais de la session.</summary>
    public void WatchRelay(RelayMonitor monitor)
    {
        Relay = monitor;
        monitor.Start();
    }

    /// <summary>Arrête la session : tous ses processus sont tués, l'écran du terminal reste lisible.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Chat.Dispose();
        Controls.Compaction?.Dispose();
        Transcript?.Dispose();
        Relay?.Dispose();
        Changes.Dispose();
        Memory.Dispose();
        Files.Dispose();
        Connection.OutputReceived -= OnOutputReceived;
        Terminal.Detach();
        Connection.Dispose();
        Shell.Dispose();
    }

    /// <summary>Dernier écran lu dans le terminal (<see cref="ScreenChanged"/>).</summary>
    public TerminalScreen Screen { get; private set; } = TerminalScreen.Blank;

    /// <summary><see cref="Screen"/> a changé (levé sur le fil de l'interface).</summary>
    public event EventHandler<TerminalScreen>? ScreenChanged;

    private void OnOutputReceived(string text)
    {
        if (LoginPrompt.Feed(text))
            Terminal.Dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                    Controls.ReportLoginRequired(DateTimeOffset.Now);
            });
        if (Interlocked.Exchange(ref _screenReadPending, 1) == 0)
            Terminal.Dispatcher.BeginInvoke(DispatcherPriority.Background, ReadScreen);
    }

    /// <summary>Relit l'écran une fois la sortie reçue affichée, une seule fois pour une rafale de sorties.</summary>
    private void ReadScreen()
    {
        Interlocked.Exchange(ref _screenReadPending, 0);
        var screen = _startup.Apply(TerminalScreen.Read(ScreenRows()));
        if (_disposed || screen == Screen)
            return;
        Screen = screen;
        ScreenChanged?.Invoke(this, screen);
        if (screen.PointerlessMenuHelp is not null)
            ReportPointerlessMenu(screen);
    }

    /// <summary>
    /// Signale un menu sans pointeur, avec sa ligne d'aide, s'il est encore l'écran lu après
    /// <see cref="PointerlessMenuDelay"/>.
    /// </summary>
    private async void ReportPointerlessMenu(TerminalScreen screen)
    {
        await Task.Delay(PointerlessMenuDelay);
        if (!_disposed && ReferenceEquals(Screen, screen))
            FormatDrift.Shared.Report(FunctionFamily.Questions, "menu du terminal sans pointeur " + ClaudeCodeFormat.Screen.Pointer,
                screen.PointerlessMenuHelp);
    }

    /// <summary>Texte d'une ligne de l'émulateur, avec la position de son premier caractère atténué.</summary>
    private static ScreenRow Row(TerminalLine line)
    {
        var text = new StringBuilder();
        var dimStart = -1;
        for (var column = 0; column < line.Length; column++)
        {
            if (dimStart < 0 && line[column] is { CodePoint: not 0 } cell && cell.Flags.HasFlag(CellFlags.Dim))
                dimStart = text.Length;
            line.AppendText(text, column, column + 1);
        }
        return new ScreenRow(text.ToString().TrimEnd(), dimStart);
    }

    private void Raise(EventHandler? handler)
    {
        if (!_disposed)
            handler?.Invoke(this, EventArgs.Empty);
    }
}
