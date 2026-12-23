using System.Diagnostics;
using System.Windows.Threading;
using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Diff;
using HAICtor.Core.Memory;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Localization;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Rpc;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;

namespace HAICtor.Sessions;

/// <summary>Ce qu'il faut pour ouvrir une session menée par un agent sans terminal.</summary>
/// <param name="Executable">Chemin du programme de l'agent.</param>
/// <param name="Variables">Variables de l'environnement de la session, ajoutées à celles de HAICtor.</param>
/// <param name="Options">Choix voulus (mode, modèle, réflexion), appliqués s'ils existent chez l'agent.</param>
/// <param name="Threads">Copies des fils de cet agent gardées par HAICtor.</param>
internal sealed record AgentSessionSetup(Session Session, string Executable, string WorkingDirectory,
    IReadOnlyDictionary<string, string> Variables, SessionOptions Options, TerminalPalette Palette,
    Func<TerminalLaunchSpec> CreateShellSpec, PastedImageFolder? PastedImages, Dispatcher Dispatcher, AgentThreads Threads);

/// <summary>
/// Session en cours d'un agent piloté sans fenêtre (Mistral Vibe, Codex) : son programme tourne dans un Job Object, le chat
/// reçoit le fil converti, les demandes d'autorisation deviennent les cartes du chat. Le terminal de l'agent est son
/// interface texte sur la même session : le programme piloté est arrêté tant qu'elle est affichée (les deux écriraient
/// la session en même temps), puis relancé au retour au chat, qui reprend le fil redonné par l'agent.
/// </summary>
internal abstract class AgentSession : IRunningSession, ISessionConsole, ISessionOptionsTarget, IPermissionResponder
{
    /// <summary>Rythme d'affichage d'une réponse en cours d'écriture.</summary>
    private static readonly TimeSpan LiveInterval = TimeSpan.FromMilliseconds(120);

    private readonly AgentThreads _threads;
    private readonly DispatcherTimer _liveTimer;
    private List<TranscriptEntry> _thread = [];
    private AgentProcess? _process;
    private bool _replaying;
    private bool _exited;

    protected AgentSession(AgentSessionSetup setup)
    {
        Setup = setup;
        _threads = setup.Threads;
        _liveTimer = new DispatcherTimer(DispatcherPriority.Background, setup.Dispatcher) { Interval = LiveInterval };
        _liveTimer.Tick += (_, _) => ShowLiveReply();
    }

    protected AgentSessionSetup Setup { get; }

    protected Dispatcher Dispatcher => Setup.Dispatcher;

    /// <summary>Nom de l'agent, dans les notices du fil.</summary>
    protected abstract string AgentName { get; }

    /// <summary>Clé du texte du bandeau affiché quand le compte de l'agent n'est pas connecté.</summary>
    protected abstract string LoginMessageKey { get; }

    /// <summary>Conversation vocale avec l'agent, null s'il n'en a pas ; lue une fois l'agent branché.</summary>
    protected virtual IVoiceConversation? Conversation => null;

    /// <summary>Désignation de la session dans le journal.</summary>
    protected string Label => $"Session {AgentName} \"{Session.Name}\"";

    protected bool IsDisposed { get; private set; }

    /// <summary>Interface texte de l'agent affichée : le programme piloté est arrêté.</summary>
    protected bool InTerminal { get; private set; }

    /// <summary>Éléments du fil affichés depuis le début de la session.</summary>
    protected IReadOnlyList<TranscriptEntry> Thread => _thread;

    /// <summary>
    /// Lance le programme de l'agent, y branche <paramref name="connect"/> et construit le chat et les panneaux. Appelé par
    /// le constructeur de la classe dérivée, une fois ses champs remplis.
    /// </summary>
    protected void Launch(Func<AgentProcess, IChatAgent> connect)
    {
        _process = Watch(StartProcess());
        try
        {
            Agent = connect(_process);
            Shell = new CommandShell(Setup.CreateShellSpec, Setup.Palette);
            Console = new CommandShell(CreateConsoleSpec, Setup.Palette);
            Controls = new SessionControls(this, Setup.Options)
            {
                Provider = Session.Provider,
                PermissionModeChoices = [],
                LoginMessageKey = LoginMessageKey,
            };
            Changes = new DiffViewModel(Setup.WorkingDirectory, text => SendTextAsync(text, submit: true));
            Memory = new MemoryViewModel(MemoryScope.ForProject(Setup.WorkingDirectory, TranscriptLocator.ProjectsRoot()), ShellLauncher.Open);
            Files = new Core.Preview.FilesViewModel(Setup.WorkingDirectory, ShellLauncher.Open);
            Chat = new ChatViewModel(this, this, Setup.PastedImages, transcriber: Agent, agentName: AgentName,
                conversation: Conversation) { AgentThread = Agent.Transcript };
            Chat.Input.Controls = Controls;
            Chat.Input.SetProject(Setup.WorkingDirectory, TranscriptLocator.ConfigDirectory());
            Chat.Input.AgentCommands = [];
            View = new SessionView(Chat, null, RunInShellAsync) { LaunchesTerminal = true };
            Console.StateChanged += (_, _) =>
            {
                if (Console.HasStopped && Chat.IsTerminalShown)
                    Chat.IsTerminalShown = false;
            };
            // Fil gardé par HAICtor affiché tout de suite, remplacé par celui que l'agent redonne à l'ouverture.
            if (Session.AgentSessionId is { } saved)
            {
                _thread = [.. _threads.Read(saved)];
                Chat.Apply(_thread, restarted: false);
            }
            Chat.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ChatViewModel.IsTerminalShown))
                    OnViewSwitched();
            };
            Agent.Changed += (_, _) => OnAgentChanged();
            Agent.Transcript.UsageChanged += (_, _) => Controls.ContextPercent = Agent.Transcript.Usage?.ContextPercent;
            Agent.Transcript.CommandsChanged += (_, _) => Chat.Input.AgentCommands = Completions(Agent.Transcript.Commands);
            Agent.Transcript.LiveReplyChanged += (_, _) => _liveTimer.Start();
        }
        catch
        {
            // Personne ne pourra arrêter cette session : le programme de l'agent ne doit pas lui survivre.
            _process.Dispose();
            throw;
        }
    }

    public Session Session => Setup.Session;

    public IChatAgent Agent { get; private set; } = null!;

    public ChatViewModel Chat { get; private set; } = null!;

    public SessionView View { get; private set; } = null!;

    public SessionControls Controls { get; private set; } = null!;

    public DiffViewModel Changes { get; private set; } = null!;

    public MemoryViewModel Memory { get; private set; } = null!;

    public Core.Preview.FilesViewModel Files { get; private set; } = null!;

    public CommandShell Shell { get; private set; } = null!;

    /// <summary>Interface texte de l'agent sur la session, lancée à l'affichage du terminal.</summary>
    public CommandShell Console { get; private set; } = null!;

    public virtual long MemoryBytes => (_process?.MemoryBytes ?? 0) + Shell.MemoryBytes + Console.MemoryBytes;

    public virtual IReadOnlyList<int> ProcessIds => [.. _process?.ProcessIds ?? [], .. Shell.ProcessIds, .. Console.ProcessIds];

    /// <summary>État pour la barre latérale : autorisation en attente, tour en cours, sinon au repos.</summary>
    public SessionState State => Agent.Permissions.Count > 0 ? SessionState.WaitingForInput
        : Agent.IsRunning ? SessionState.Running
        : SessionState.Idle;

    public DateTimeOffset? IdleSince { get; set; }

    public WaitReason WaitReason => Agent.Permissions switch
    {
        [] => WaitReason.Finished,
        [var first, ..] when QuestionTools.Contains(first.Tool) => WaitReason.Question,
        _ => WaitReason.Permission,
    };

    /// <summary>
    /// Rien ne serait perdu à l'arrêt : session ouverte chez l'agent (sa reprise la retrouve), aucun tour, message ni
    /// demande en attente, chat affiché et non l'interface texte.
    /// </summary>
    public virtual bool IsAtRest => Agent.SessionId is not null && State == SessionState.Idle && !Chat.IsStarting && !InTerminal;

    /// <summary>La conversation a un fil à résumer, ou un tour en cours.</summary>
    public bool HasThread => _thread.Count > 0 || Agent.IsRunning;

    /// <summary>Un tour a commencé ou fini, une demande est arrivée ou partie (fil de l'interface).</summary>
    public event EventHandler? StateChanged;

    /// <summary>Le programme de l'agent s'est arrêté (fil de l'interface).</summary>
    public event EventHandler? Exited;

    /// <summary>Commande exécutée dans le terminal de commandes de la session (onglet "Terminal").</summary>
    public event EventHandler? ShellRequested;

    /// <summary>
    /// Ouvre la session chez l'agent (nouvelle ou reprise), applique les choix voulus puis rend la saisie. Faux si le
    /// compte n'est pas connecté (bandeau de connexion affiché).
    /// </summary>
    public async Task<bool> OpenAsync()
    {
        var saved = Session.AgentSessionId;
        _replaying = saved is not null;
        try
        {
            await OpenAgentAsync(saved);
        }
        catch (RpcException exception) when (IsLoginRequired(exception))
        {
            Log.Info($"{Label} : compte non connecté");
            Controls.ReportLoginRequired(DateTimeOffset.Now);
            return false;
        }
        finally
        {
            _replaying = false;
        }
        if (saved is not null)
            TakeReplay();
        await ApplyWantedAsync();
        Chat.Ready();
        OnOpened();
        return true;
    }

    /// <summary>Connexion au compte par le navigateur, puis ouverture de la session.</summary>
    public async Task<bool> LoginAsync()
    {
        await LoginAgentAsync();
        Controls.ReportLoggedIn(DateTimeOffset.Now);
        return await OpenAsync();
    }

    /// <summary>Message validé : envoyé à l'agent. Échap seul (bouton d'arrêt) : le tour est arrêté.</summary>
    public async Task SendTextAsync(string text, bool submit)
    {
        if (IsDisposed || InTerminal)
            return;
        if (!submit)
        {
            if (text == ChatViewModel.Escape)
                await Agent.CancelAsync();
            return;
        }
        if (text.Length == 0)
            return;
        try
        {
            await SubmitAsync(text);
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            if (InTerminal || IsDisposed)
                return;
            Log.Error($"{Label} : message refusé", exception);
            Agent.Transcript.AddNotice(AgentName, exception.Message);
            OnAgentChanged();
        }
    }

    /// <summary>
    /// Réponse à une demande faite sur la conversation par un petit modèle, sans rien montrer dans le fil : résumé avant le
    /// passage à un autre agent. Null sur un échec.
    /// </summary>
    public abstract Task<string?> SummarizeAsync(string request);

    public abstract Task SendQuietCommandAsync(string command);

    public abstract Task SetPermissionModeAsync(PermissionMode mode);

    public abstract Task SetModelAsync(string model);

    public abstract Task SetEffortAsync(string effort);

    public void Answer(RelayPermission request, PermissionAnswer answer) => Agent.Answer(request, answer);

    /// <summary>Pas de terminal où poser la question : la demande est refusée.</summary>
    public void Release(RelayPermission request) => Agent.Answer(request, PermissionChoice.Deny);

    /// <summary>Pause demandée : l'agent n'en a pas, le tour est arrêté.</summary>
    public void Pause(bool requested)
    {
        if (requested && !IsDisposed && !InTerminal)
            Agent.CancelAsync().Forget();
    }

    public Task RunInShellAsync(string command)
    {
        if (IsDisposed)
            return Task.CompletedTask;
        ShellRequested?.Invoke(this, EventArgs.Empty);
        return Shell.RunAsync(command);
    }

    /// <summary>Lance le programme de l'agent.</summary>
    protected abstract AgentProcess StartProcess();

    /// <summary>Commande de l'interface texte de l'agent, reprise sur la session en cours.</summary>
    /// <param name="variables">Variables de l'environnement de la session, avec le PATH du poste.</param>
    protected abstract TerminalLaunchSpec ConsoleSpec(IReadOnlyDictionary<string, string?> variables);

    /// <summary>Ouvre la session <paramref name="sessionId"/> chez l'agent, ou une nouvelle.</summary>
    protected abstract Task OpenAgentAsync(string? sessionId);

    /// <summary>Reprend la session en cours sur un programme relancé.</summary>
    protected abstract Task ReopenAgentAsync(AgentProcess process);

    protected abstract Task LoginAgentAsync();

    protected abstract bool IsLoginRequired(RpcException exception);

    /// <summary>Envoie un message à l'agent.</summary>
    protected abstract Task SubmitAsync(string text);

    /// <summary>Applique les choix voulus une fois la session ouverte.</summary>
    protected virtual Task ApplyWantedAsync() => Task.CompletedTask;

    /// <summary>Session ouverte, ou reprise au retour du terminal.</summary>
    protected virtual void OnOpened()
    {
    }

    /// <summary>Le terminal va s'afficher : le programme de l'agent s'arrête.</summary>
    protected virtual void OnEnteringTerminal() => Chat.Dictation.Cancel();

    /// <summary>L'agent a du nouveau : fil, tour, demandes.</summary>
    protected void OnAgentChanged()
    {
        if (IsDisposed || _replaying)
            return;
        var entries = Agent.Transcript.TakeReady();
        if (entries.Count > 0)
        {
            Chat.Apply(entries, restarted: false);
            _thread.AddRange(entries);
            SaveThread();
        }
        ShowLiveReply();
        Chat.TaskList.Update(Agent.Transcript.Tasks);
        var permissions = Agent.Permissions;
        var state = Agent.IsRunning || permissions.Count > 0 ? SessionState.Running : SessionState.Idle;
        Chat.ApplyRelay(new HookSnapshot(state, DateTimeOffset.Now, permissions.Count > 0)
        {
            Question = permissions.Any(request => QuestionTools.Contains(request.Tool)),
        }, permissions);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowLiveReply()
    {
        _liveTimer.Stop();
        if (!IsDisposed && !_replaying)
            Chat.ShowLiveReply(Agent.Transcript.LiveReply);
    }

    private static List<CompletionItem> Completions(IReadOnlyList<AgentCommand> commands) => commands
        .Select(command => new CompletionItem("/" + command.Name, command.IsSkill ? command.Description : Localizer.Instance[command.Description],
            command.IsSkill ? CompletionKind.Skill : CompletionKind.Command))
        .ToList();

    private AgentProcess Watch(AgentProcess process)
    {
        process.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (process == _process)
                OnExited();
        });
        return process;
    }

    private TerminalLaunchSpec CreateConsoleSpec()
    {
        var variables = Setup.Variables.ToDictionary(pair => pair.Key, pair => (string?)pair.Value);
        variables["PATH"] = Core.Prerequisites.ExecutableLocator.RegistryPath();
        return ConsoleSpec(variables);
    }

    private void OnViewSwitched()
    {
        if (Chat.IsTerminalShown)
            EnterTerminal();
        else
            LeaveTerminalAsync().Forget();
    }

    /// <summary>
    /// Terminal demandé : le tour en cours s'arrête avec le programme piloté, puis l'interface texte de l'agent reprend la
    /// session. Session pas encore ouverte (compte non connecté) : le chat reste affiché.
    /// </summary>
    private void EnterTerminal()
    {
        if (IsDisposed || InTerminal || _process is null || Agent.SessionId is null)
        {
            if (!InTerminal)
                Dispatcher.BeginInvoke(() => Chat.IsTerminalShown = false);
            return;
        }
        InTerminal = true;
        OnEnteringTerminal();
        var process = _process;
        _process = null;
        process.Dispose();
        if (Console.EnsureStarted())
        {
            View.SetTerminal(Console.Terminal);
            Log.Info($"{Label} : interface texte de l'agent affichée");
            return;
        }
        Agent.Transcript.AddNotice(AgentName, Console.StartError ?? "");
        Dispatcher.BeginInvoke(() => Chat.IsTerminalShown = false);
    }

    /// <summary>
    /// Retour au chat : l'interface texte est arrêtée, l'agent relancé, le fil qu'il redonne remplace l'ancien. La reprise
    /// attend la mort des processus du terminal, qui gardent parfois la session (verrou d'écriture de Codex). En cas
    /// d'échec, le fil gardé par HAICtor reste affiché, seule la notice s'y ajoute.
    /// </summary>
    private async Task LeaveTerminalAsync()
    {
        if (IsDisposed || !InTerminal)
            return;
        var dying = Console.ProcessIds;
        Console.Stop();
        View.SetTerminal(null);
        _process = Watch(StartProcess());
        _replaying = true;
        var resumed = false;
        try
        {
            await WaitForExitAsync(dying);
            await ReopenAgentAsync(_process);
            resumed = true;
        }
        catch (Exception exception) when (exception is RpcException or IOException)
        {
            Log.Error($"{Label} : reprise après le terminal refusée", exception);
            Agent.Transcript.AddNotice(AgentName, exception.Message);
        }
        finally
        {
            _replaying = false;
            InTerminal = false;
        }
        if (IsDisposed)
            return;
        if (resumed)
            TakeReplay();
        OnAgentChanged();
        OnOpened();
    }

    /// <summary>
    /// Mort réelle des processus du terminal tués par l'arrêt, bornée à 10 s et hors du fil de l'interface : Codex garde le
    /// verrou d'écriture du fil jusqu'à elle, la reprise échouerait sinon.
    /// </summary>
    private static Task WaitForExitAsync(IReadOnlyList<int> processIds)
    {
        if (processIds.Count == 0)
            return Task.CompletedTask;
        return Task.Run(() =>
        {
            var deadline = Environment.TickCount64 + 10000;
            foreach (var id in processIds)
            {
                var remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
                if (remaining == 0)
                    return;
                try
                {
                    using var process = Process.GetProcessById(id);
                    process.WaitForExit(remaining);
                }
                catch (SystemException)
                {
                    // Déjà terminé ou injoignable : on n'attend pas plus.
                }
            }
        });
    }

    /// <summary>
    /// Fil redonné par l'agent à la reprise : il remplace celui du chat et sa copie. Rien de redonné (session perdue par
    /// l'agent) : la copie reste affichée.
    /// </summary>
    private void TakeReplay()
    {
        Agent.Transcript.Flush();
        var replayed = Agent.Transcript.TakeReady();
        if (replayed.Count == 0)
            return;
        Chat.Apply(replayed, restarted: true);
        _thread = [.. replayed];
        SaveThread();
    }

    private void SaveThread()
    {
        if (Agent.SessionId is { } id)
            _threads.Save(id, _thread);
    }

    private void OnExited()
    {
        if (_exited || IsDisposed)
            return;
        _exited = true;
        Exited?.Invoke(this, EventArgs.Empty);
    }

    public virtual void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;
        _liveTimer.Stop();
        Chat.Dispose();
        Agent.Dispose();
        Changes.Dispose();
        Memory.Dispose();
        Files.Dispose();
        Shell.Dispose();
        Console.Dispose();
        _process?.Dispose();
    }
}
