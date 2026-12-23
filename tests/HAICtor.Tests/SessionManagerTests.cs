using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeApp;
using HAICtor.Core.Compaction;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;
using HAICtor.Sessions;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>
/// Sessions actives de la zone centrale, avec cmd.exe à la place de Claude Code. Rien n'est affiché :
/// les contrôles restent hors de toute fenêtre, sur le thread STA des tests.
/// </summary>
public sealed partial class SessionManagerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Espace de travail d'essai : un projet, un environnement, une barre latérale et la zone centrale.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();

        /// <param name="claude">Claude Code invisible du compactage ; par défaut un faux qui échoue.</param>
        /// <param name="external">Détection d'une session ouverte ailleurs ; par défaut aucun processus.</param>
        /// <param name="autoCompact">Compactage automatique ; par défaut désactivé.</param>
        /// <param name="mover">Déplacement des historiques ; par défaut celui de HAICtor.</param>
        public Fixture(Func<SessionLaunchInfo, TerminalLaunchSpec> createSpec, FakeBackgroundClaude? claude = null,
            ExternalSessionDetector? external = null, AutoCompactSettings? autoCompact = null, TranscriptMover? mover = null,
            TimeSpan? sleepAfter = null, Func<bool>? sleepSkipsRemoteControl = null, Func<long?>? sleepAboveMemory = null,
            Func<long>? usedMemory = null, Func<string?>? vibeAcp = null, Func<IReadOnlyList<int>>? vibeProcessIds = null,
            Func<string?>? codexPath = null, Func<string>? summaryModel = null)
        {
            Store = new WorkspaceStore(new AppPaths(_temp.Path));
            Project = Store.AddProject(null, "Scierie", _temp.Path);
            Environment = Project.Environments.Single();
            Store.UpdateEnvironment(Environment, "Local", new() { ["HAICTOR_ESSAI"] = "1" });
            // Dossier des .jsonl déjà là, comme chez Claude Code après la première session : surveillé dès le
            // lancement, un .jsonl écrit est lu aussitôt au lieu d'attendre la relecture périodique (2 s).
            Directory.CreateDirectory(TranscriptFolder);
            Sidebar = new SidebarViewModel(Store, new AppSettings(), Dialogs);
            Placeholder = new TextBlock();
            Host = new ContentControl { Content = Placeholder, Width = 800, Height = 400 };
            Theme = new ThemeManager(UiThread.Application);
            Theme.Apply(ThemeChoice.Dark);
            Manager = new SessionManager(Host, Store, Sidebar, Theme, Dialogs, createSpec, ProjectsRoot)
            {
                CreateShellSpec = info => new("cmd.exe", ["/q"], info.WorkingDirectory,
                    info.EnvironmentVariables.ToDictionary(pair => pair.Key, pair => (string?)pair.Value)),
                BackgroundClaude = claude ?? new FakeBackgroundClaude(),
                ExternalSessions = external ?? new ExternalSessionDetector { CommandLines = () => [] },
                AutoCompact = () => autoCompact ?? AutoCompactSettings.Disabled,
                IsWindowActive = () => WindowActive,
                RunWithProgress = (_, _, work) => work(),
                Mover = mover ?? new TranscriptMover(),
                SleepAfter = () => sleepAfter,
                SleepSkipsRemoteControl = sleepSkipsRemoteControl ?? (() => false),
                SleepAboveMemory = sleepAboveMemory ?? (() => null),
                UsedMemory = usedMemory ?? (() => 0),
                VibeAcp = vibeAcp ?? (() => null),
                VibeGate = new Core.Prerequisites.UpdateGate(),
                VibeProcessIds = vibeProcessIds ?? (() => []),
                CodexPath = codexPath ?? (() => null),
                CodexGate = new Core.Prerequisites.UpdateGate(),
                CodexProcessIds = () => [],
                SummaryModel = summaryModel ?? (() => ""),
            };
        }

        /// <summary>Fenêtre de HAICtor active (inactive par défaut : la zone centrale n'est dans aucune fenêtre).</summary>
        public bool WindowActive { get; set; }

        /// <summary>Dossier des fichiers .jsonl d'essai, à la place de celui de Claude Code.</summary>
        public string ProjectsRoot => System.IO.Path.Combine(_temp.Path, "projects");

        /// <summary>Dossier des fichiers .jsonl du projet.</summary>
        public string TranscriptFolder => System.IO.Path.Combine(ProjectsRoot, TranscriptLocator.EncodeFolder(Project.Folder));

        /// <summary>Écrit le fichier .jsonl de la session, comme Claude Code.</summary>
        public void WriteTranscript(Session session, params string[] lines)
        {
            Directory.CreateDirectory(TranscriptFolder);
            File.WriteAllText(System.IO.Path.Combine(TranscriptFolder, TranscriptLocator.FileName(session.ClaudeSessionId)), string.Join("\n", lines) + "\n");
        }

        public ScriptedDialogs Dialogs { get; } = new();
        public WorkspaceStore Store { get; }
        public Project Project { get; }
        public EnvironmentProfile Environment { get; }
        public SidebarViewModel Sidebar { get; }
        public TextBlock Placeholder { get; }
        public ContentControl Host { get; }
        public ThemeManager Theme { get; }
        public SessionManager Manager { get; }

        /// <summary>Nouvelle session par le menu de l'environnement, comme l'utilisateur : elle est lancée aussitôt.</summary>
        public SessionNode NewSession()
        {
            var projectNode = Sidebar.AllNodes().OfType<ProjectNode>().Single(p => p.Project == Project);
            projectNode.Actions.Single(a => a.Header == "New session").Command.Execute(null);
            return Assert.IsType<SessionNode>(Sidebar.SelectedNode);
        }

        /// <summary>Hook SessionStart de la session, comme HAICtor.Relay.</summary>
        public void WriteSessionStart(Session session, string source, Guid? claudeSessionId = null) =>
            WriteHook(session, new RelayEvent(DateTimeOffset.Now, HookActivity.SessionStart, Source: source, Session: claudeSessionId?.ToString()));

        /// <summary>Hook de la session, comme HAICtor.Relay.</summary>
        public void WriteHook(Session session, RelayEvent hook)
        {
            var folder = RelayFiles.SessionFolder(Store.Paths.RelayDirectory, RelayFiles.Key(session.Id))!;
            File.AppendAllText(System.IO.Path.Combine(folder, RelayFiles.EventsFileName), hook.ToLine() + "\n");
        }

        public SessionNode Node(Session session) => Sidebar.AllNodes().OfType<SessionNode>().Single(n => n.Session == session);

        public void Dispose()
        {
            Manager.Dispose();
            Theme.Apply(ThemeChoice.Light);
            Theme.Dispose();
            Sidebar.Dispose();
            _temp.Dispose();
        }
    }

    private static TerminalLaunchSpec Command(string command) => new("cmd.exe", ["/c", command]);

    /// <summary>
    /// Faux Claude Code : comme lui, il perd ce qui est tapé avant que son invite ne lise le clavier, puis active le
    /// collage encadré (mode 2004) et répète chaque ligne reçue ("recu:...").
    /// </summary>
    private static TerminalLaunchSpec FakeClaude(SessionLaunchInfo info)
    {
        const string script = "Start-Sleep -Milliseconds 300;$Host.UI.RawUI.FlushInputBuffer(); [Console]::Write([char]27 + '[?2004h'); "
            + "while ($true) { [Console]::WriteLine('recu:' + [Console]::ReadLine()) }";
        return new("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))],
            info.WorkingDirectory);
    }

    /// <summary>Texte du terminal hors fenêtre, donc sans largeur : il revient à la ligne à chaque caractère, retours retirés.</summary>
    private static string ScreenText(TerminalControl terminal) =>
        terminal.Emulator.GetText(new(0, 0), new(terminal.Emulator.LineCount - 1, terminal.Columns)).Replace("\r", "").Replace("\n", "");

    /// <summary>Traite la file du thread d'interface jusqu'à ce que la condition soit vraie.</summary>
    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(20);
        }
        Assert.True(condition(), "Condition non atteinte dans le délai.");
    }

    /// <summary>Attend la fin d'une tâche lancée sur le fil d'interface, en traitant sa file, puis relaie son erreur.</summary>
    private static void Wait(Task task)
    {
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void AssertAllExited(IEnumerable<int> processIds)
    {
        foreach (var id in processIds)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                Assert.True(process.WaitForExit(5000), $"Le processus {id} tourne encore.");
            }
            catch (ArgumentException)
            {
                // Déjà terminé.
            }
        }
    }

    [Fact]
    public void ClaudeSpec_NewSessionThenResume()
    {
        var id = Guid.NewGuid();
        var variables = new Dictionary<string, string> { ["MODE"] = "essai" };
        var info = new SessionLaunchInfo(Guid.NewGuid(), @"C:\Travail", variables, id, Resume: false, RemoteControl: true);

        var created = SessionManager.ClaudeSpec(info);
        var resumed = SessionManager.ClaudeSpec(info with { Resume = true, RemoteControl = false });

        // Chemin complet si Claude Code est installé sur le poste, sinon le nom cherché dans le PATH.
        Assert.Equal("claude", Path.GetFileNameWithoutExtension(created.FileName));
        Assert.Equal(["--session-id", id.ToString(), "--remote-control"], created.Arguments);
        Assert.Equal(@"C:\Travail", created.WorkingDirectory);
        Assert.Equal("essai", created.Environment!["MODE"]);
        Assert.Equal(["--resume", id.ToString()], resumed.Arguments);
    }

    [Fact]
    public void ClaudeSpec_PassesRememberedChoices()
    {
        var id = Guid.NewGuid();
        var options = new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "sonnet", Effort = "max" };
        var info = new SessionLaunchInfo(Guid.NewGuid(), @"C:\Travail", new Dictionary<string, string>(), id, Resume: true, RemoteControl: false, options);

        Assert.Equal(["--resume", id.ToString(), "--permission-mode", "auto", "--model", "sonnet", "--effort", "max"],
            SessionManager.ClaudeSpec(info).Arguments);
    }

    [Fact]
    public void Start_WithoutTranscript_StartsNewSessionUnderSameId()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });

            // Lancée puis fermée avant le premier échange : aucun fichier .jsonl, pas de --resume.
            var node = fixture.NewSession();
            node.Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            Assert.False(node.Session.NeverStarted);
            fixture.Manager.Start(node.Session);
            Assert.False(launched[^1].Resume);
            Assert.Equal(node.Session.ClaudeSessionId, launched[^1].ClaudeSessionId);

            // Fichier .jsonl écrit : reprise.
            fixture.Node(node.Session).Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            fixture.WriteTranscript(node.Session, TranscriptLines.Prompt("Bonjour"));
            fixture.Manager.Start(node.Session);
            Assert.True(launched[^1].Resume);
            fixture.Node(node.Session).Actions.Single(a => a.Header == "Stop").Command.Execute(null);
        });
    }

    [Fact]
    public void SessionBar_FollowsShownSessionAndRemembersChoices()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            fixture.Store.SetLaunchOptions(fixture.Store.AddSession(fixture.Project, fixture.Environment, "Ancienne"),
                new SessionOptions { Model = "haiku" });

            // Nouvelle session : lancée avec les derniers choix de l'environnement, barre reliée à elle.
            var node = fixture.NewSession();
            var active = fixture.Manager.Find(node.Session)!;
            Assert.Equal("haiku", launched[^1].Options!.Model);
            Assert.Same(active.Controls, fixture.Manager.Bar.Current);
            Assert.Equal("haiku", active.Controls.Model);

            // Choix fait dans la barre : mémorisé dans l'environnement.
            active.Controls.Effort = "low";
            Assert.Equal("low", fixture.Environment.LaunchOptions!.Effort);

            // Fichier de la session : contexte et mode changé par Maj+Tab dans le terminal.
            fixture.WriteTranscript(node.Session, TranscriptLines.Prompt("Bonjour", permissionMode: "plan"), TranscriptLines.Assistant(null, 50_000));
            PumpUntil(() => active.Controls.PermissionMode == PermissionMode.Plan && fixture.Manager.Bar.ContextText == "Context 25%");
            Assert.Equal(PermissionMode.Plan, fixture.Environment.LaunchOptions!.PermissionMode);

            // Arrêt : la barre reste, avec les choix du prochain lancement, sans terminal ni compactage.
            node.Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            var stopped = fixture.Manager.Bar.Current!;
            Assert.NotSame(active.Controls, stopped);
            Assert.True(stopped.IsStopped);
            Assert.False(stopped.CanCompact);
            Assert.False(fixture.Manager.Bar.CanToggleView);
            Assert.Equal((PermissionMode.Plan, "haiku", "low"), (stopped.PermissionMode, stopped.Model, stopped.Effort));
            Assert.Equal(node.Session.LastExchangeAt, stopped.LastExchangeAt);
            PumpUntil(() => fixture.Manager.Bar.ContextText == "Context 25%");

            // Choix changé à l'arrêt : gardé pour la reprise.
            stopped.Model = "opus";
            Assert.Equal("opus", node.Session.LaunchOptions!.Model);
            fixture.Manager.Start(node.Session);
            Assert.Equal("opus", launched[^1].Options!.Model);
            Assert.Same(fixture.Manager.Find(node.Session)!.Controls, fixture.Manager.Bar.Current);
            Assert.True(fixture.Manager.Bar.CanToggleView);
            fixture.Node(node.Session).Actions.Single(a => a.Header == "Stop").Command.Execute(null);
        });
    }

    [Fact]
    public void NewSession_StartsWithGeneralSetting_AndResumeKeepsItsOwnChoices()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            var general = new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "opus", Effort = "high" };
            fixture.Store.DefaultLaunchOptions = () => general;

            // Environnement sans choix propre : lancement et barre avec le réglage général, environnement laissé sans choix.
            var node = fixture.NewSession();
            var active = fixture.Manager.Find(node.Session)!;
            Assert.Equal(general, launched[^1].Options);
            Assert.Equal(["--session-id", node.Session.ClaudeSessionId.ToString(), "--permission-mode", "auto", "--model", "opus",
                "--effort", "high", "--remote-control"], SessionManager.ClaudeSpec(launched[^1]).Arguments);
            Assert.Same(active.Controls, fixture.Manager.Bar.Current);
            Assert.Equal((PermissionMode.Auto, "opus", "high"), (active.Controls.PermissionMode, active.Controls.Model, active.Controls.Effort));
            Assert.Equal(general, node.Session.LaunchOptions);
            Assert.Null(fixture.Environment.LaunchOptions);

            // Réglage général changé : la session reprise garde les siens.
            node.Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            fixture.WriteTranscript(node.Session, TranscriptLines.Prompt("Bonjour"));
            general = new SessionOptions { Model = "haiku" };
            fixture.Manager.Start(node.Session);
            Assert.True(launched[^1].Resume);
            Assert.Equal(new SessionOptions { PermissionMode = PermissionMode.Auto, Model = "opus", Effort = "high" }, launched[^1].Options);
            Assert.Equal("opus", fixture.Manager.Bar.Current!.Model);
            fixture.Node(node.Session).Actions.Single(a => a.Header == "Stop").Command.Execute(null);
        });
    }

    [Fact]
    public void StartSelectStopAndClose_KeepTerminalsAndKillProcesses()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });

            // Nouvelle session sans message : lancée avec son identifiant, terminal affiché, état "inactive".
            var first = fixture.NewSession();
            var firstActive = Assert.Single(fixture.Manager.Active);
            Assert.Same(firstActive.View, fixture.Host.Content);
            Assert.Equal(SessionState.Idle, first.State);
            Assert.False(launched[0].Resume);
            Assert.Equal(first.Session.ClaudeSessionId, launched[0].ClaudeSessionId);
            Assert.Equal(TerminalPalette.Dark, firstActive.Terminal.Palette);

            var second = fixture.NewSession();
            var secondActive = fixture.Manager.Find(second.Session)!;
            Assert.Same(secondActive.View, fixture.Host.Content);

            // Changer de sélection retrouve le même terminal.
            fixture.Sidebar.SelectedNode = fixture.Node(first.Session);
            Assert.Same(firstActive.View, fixture.Host.Content);

            // Mémoire affichée à côté de l'état, palette qui suit le thème.
            PumpUntil(() => firstActive.Connection.Job.GetProcessIds().Count >= 2);
            fixture.Manager.RefreshMemory();
            Assert.EndsWith(" MB", fixture.Node(first.Session).Detail);
            fixture.Theme.Apply(ThemeChoice.Light);
            Assert.Equal(TerminalPalette.Light, firstActive.Terminal.Palette);
            Assert.Equal(TerminalPalette.Light, secondActive.Terminal.Palette);

            // Arrêt : processus tués, état terminé sans mémoire, chat toujours affiché, prêt à relancer.
            var firstProcesses = firstActive.Connection.Job.GetProcessIds();
            fixture.Node(first.Session).Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            AssertAllExited(firstProcesses);
            Assert.Equal("Ended", fixture.Node(first.Session).Detail);
            Assert.Same(firstActive.View, fixture.Host.Content);
            Assert.True(firstActive.Chat.IsEnded);
            Assert.Null(fixture.Manager.Find(first.Session));

            // Reprise : même identifiant, avec --resume.
            fixture.WriteTranscript(first.Session, TranscriptLines.Prompt("Bonjour"));
            fixture.Node(first.Session).Actions.Single(a => a.Header == "Resume").Command.Execute(null);
            Assert.True(launched[^1].Resume);
            Assert.Equal(first.Session.ClaudeSessionId, launched[^1].ClaudeSessionId);

            // Fermeture de l'application : plus aucun processus.
            var remaining = fixture.Manager.Active.SelectMany(a => a.Connection.Job.GetProcessIds()).ToList();
            Assert.NotEmpty(remaining);
            fixture.Manager.Dispose();
            AssertAllExited(remaining);
            Assert.Empty(fixture.Manager.Active);
        });
    }

    [Fact]
    public void AppClosedDuringTurn_ReopenedSessionIsNotSeenAsOpenElsewhere()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "En plein tour");
            fixture.Sidebar.Rebuild();
            fixture.Manager.Start(session);

            // Tour lancé il y a 30 s : la dernière activité n'est enregistrée qu'au changement d'état suivant.
            session.LastActiveAt = DateTime.Now.AddSeconds(-30);
            fixture.Store.SaveSessions();
            fixture.WriteTranscript(session, $$"""{"type":"assistant","timestamp":"{{DateTimeOffset.Now:O}}"}""");

            // HAICtor fermé en plein tour, puis relancé dans la minute.
            fixture.Manager.Dispose();
            var reloaded = new WorkspaceStore(fixture.Store.Paths).Sessions.Single(s => s.Id == session.Id);
            var transcript = System.IO.Path.Combine(fixture.TranscriptFolder, TranscriptLocator.FileName(session.ClaudeSessionId));
            Assert.False(new ExternalSessionDetector { CommandLines = () => [] }
                .IsRunningElsewhere(session.ClaudeSessionId, transcript, reloaded.LastActiveAt));
        });
    }

    [Fact]
    public void WorkingSessions_ListsOnlySessionsAtWork()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var working = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Au travail");
            var idle = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Inactive");
            fixture.Sidebar.Rebuild();
            Assert.Empty(fixture.Manager.WorkingSessions());

            // Lancée avec un message à envoyer : en cours. Lancée sans message : inactive.
            fixture.Manager.Start(working, "Bonjour");
            fixture.Manager.Start(idle);
            PumpUntil(() => fixture.Manager.WorkingSessions().Count == 1);
            Assert.Same(working, Assert.Single(fixture.Manager.WorkingSessions()));

            fixture.Manager.Stop(working);
            Assert.Empty(fixture.Manager.WorkingSessions());
        });
    }

    [Fact]
    public void UpdateRestart_AsksPendingQuestionAgainAtStartup()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(FakeClaude);
            var asking = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Question");
            var idle = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Inactive");
            fixture.Sidebar.Rebuild();
            fixture.Manager.Start(asking);
            fixture.Manager.Start(idle);
            var at = DateTimeOffset.Now;
            fixture.WriteHook(asking, new RelayEvent(at, HookActivity.UserPromptSubmit));
            fixture.WriteHook(asking, new RelayEvent(at.AddSeconds(1), HookActivity.PreToolUse, Tool: "AskUserQuestion"));
            PumpUntil(() => fixture.Manager.Find(asking)!.Activity.State == SessionState.WaitingForInput);

            // Fermeture pour la mise à jour : seule la session qui attend une réponse est notée, le texte non envoyé
            // de chaque session est gardé.
            fixture.Manager.Find(asking)!.Chat.Draft = "Réponse en cours";
            fixture.Manager.Find(idle)!.Chat.Draft = "Brouillon";
            Assert.True(fixture.Manager.IsTyping());
            fixture.Manager.KeepForRestart();
            fixture.Manager.Dispose();
            var reloaded = new WorkspaceStore(fixture.Store.Paths).Sessions;
            Assert.True(reloaded.Single(s => s.Id == asking.Id).AskAgainAtStartup);
            Assert.False(reloaded.Single(s => s.Id == idle.Id).AskAgainAtStartup);
            Assert.Equal("Brouillon", reloaded.Single(s => s.Id == idle.Id).UnsentDraft);

            // Démarrage suivant : relancée avec le message qui demande de reposer la question, une seule fois.
            var host = new ContentControl { Content = new TextBlock(), Width = 800, Height = 400 };
            using var restarted = new SessionManager(host, fixture.Store, fixture.Sidebar, fixture.Theme, fixture.Dialogs,
                FakeClaude, fixture.ProjectsRoot);
            fixture.Sidebar.SelectedNode = null;
            restarted.AskAgainAfterUpdate();
            var active = restarted.Find(asking)!;
            Assert.Null(restarted.Find(idle));
            Assert.False(asking.AskAgainAtStartup);
            Assert.Equal("Réponse en cours", active.Chat.Draft);
            Assert.False(restarted.IsTyping());
            Assert.Null(idle.UnsentDraft);
            fixture.WriteSessionStart(asking, "resume");
            PumpUntil(() => ScreenText(active.Terminal).Contains("recu:HAICtor"));
            Assert.IsType<TextBlock>(host.Content);
        });
    }

    [Fact]
    public void WorkingSessionsDialog_NamesEachWorkingSession()
    {
        var first = new Session { Name = "Ordre EtherCAT" };
        var second = new Session { Name = "Arrêt automatique" };
        var nl = System.Environment.NewLine;

        Assert.Equal($"1 session is working:{nl}  - Ordre EtherCAT", WorkingSessionsDialog.Describe([first]));
        Assert.Equal($"2 sessions are working:{nl}  - Ordre EtherCAT{nl}  - Arrêt automatique",
            WorkingSessionsDialog.Describe([first, second]));
    }

    [Fact]
    public void CommandShell_StartsOnDemandRunsCommandAndStopsWithSession()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var requested = new List<ActiveSession?>();
            fixture.Manager.ShellRequested += (_, active) => requested.Add(active);
            var node = fixture.NewSession();
            var active = fixture.Manager.Find(node.Session)!;

            // Rien n'est lancé avec la session : le shell attend l'onglet ou une commande.
            Assert.Null(active.Shell.Terminal);
            Assert.False(active.Shell.IsRunning);

            // Commande envoyée : onglet demandé, shell lancé dans le dossier de la session avec son environnement.
            _ = active.RunInShellAsync("echo HAICtor_%HAICTOR_ESSAI%& cd");
            Assert.Equal([active], requested);
            var shell = active.Shell.Terminal!;
            Assert.Equal(TerminalPalette.Dark, shell.Palette);
            string Screen() => shell.Emulator.GetText(new(0, 0), new(shell.Emulator.LineCount - 1, shell.Columns));
            PumpUntil(() => Screen().Contains("HAICtor_1") && Screen().Split('\n').Any(line => line.TrimEnd('\r') == fixture.Project.Folder));
            fixture.Theme.Apply(ThemeChoice.Light);
            Assert.Equal(TerminalPalette.Light, shell.Palette);

            // Arrêt de la session : les processus du shell sont tués avec elle.
            var processes = active.Shell.Connection!.Job.GetProcessIds();
            Assert.NotEmpty(processes);
            node.Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            AssertAllExited(processes);
            Assert.False(active.Shell.IsRunning);
        });
    }

    [Fact]
    public void Transcript_GivesWaitingStateAndContext()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var shown = new List<TranscriptSnapshot?>();
            fixture.Manager.ShownTranscriptChanged += (_, transcript) => shown.Add(transcript?.Snapshot);
            var node = fixture.NewSession();

            // Pas encore de fichier .jsonl : la nouvelle session, lancée sans message, ne fait rien.
            PumpUntil(() => node.State == SessionState.Idle);
            // Lignes écrites après le lancement (celles d'avant, d'une reprise, ne disent rien de son état).
            var seconds = (int)Math.Ceiling((DateTimeOffset.Now - TranscriptLines.Start).TotalSeconds);
            string[] turn = [TranscriptLines.Prompt("Bonjour", seconds), TranscriptLines.Assistant(null, 50_000, seconds)];
            fixture.WriteTranscript(node.Session, turn);
            PumpUntil(() => node.State == SessionState.Running && node.Detail.EndsWith("Context 25%"));
            Assert.Equal(SessionState.Running, shown[^1]?.State);

            // Fin de la réponse, fenêtre inactive : réponse pas encore vue, jusqu'au retour dans la fenêtre.
            fixture.WriteTranscript(node.Session, [.. turn, TranscriptLines.Assistant("end_turn", 50_000, seconds + 1)]);
            PumpUntil(() => node.State == SessionState.Finished);
            // Lignes datées à la seconde supérieure : la fenêtre redevient active après leur heure, comme en vrai.
            PumpUntil(() => DateTimeOffset.Now > TranscriptLines.Start.AddSeconds(seconds + 1));
            fixture.WindowActive = true;
            fixture.Manager.OnWindowActivated();
            Assert.Equal(SessionState.Idle, node.State);

            // Arrêt : plus de jauge de contexte, le volet droit garde l'état lu dans le fichier.
            node.Actions.Single(a => a.Header == "Stop").Command.Execute(null);
            Assert.Equal("Ended", node.Detail);
            Assert.NotNull(shown[^1]);
        });
    }

    [Fact]
    public void IdleSession_NotShown_IsPutToSleepWithItsDraft()
    {
        UiThread.Run(() =>
        {
            var skipRemoteControl = true;
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), sleepAfter: TimeSpan.Zero,
                sleepSkipsRemoteControl: () => skipRemoteControl);
            var first = fixture.NewSession();
            PumpUntil(() => first.State == SessionState.Idle);
            var active = fixture.Manager.Find(first.Session)!;
            active.Chat.SetDraft("à finir");
            var processIds = active.Connection.Job.GetProcessIds();

            // Session affichée : jamais mise en veille.
            fixture.Manager.SleepIdleSessions();
            Assert.NotNull(fixture.Manager.Find(first.Session));

            // Une autre session affichée : la première, inactive, est arrêtée et sa saisie est gardée.
            var second = fixture.NewSession();
            PumpUntil(() => second.State == SessionState.Idle);
            // Remote Control (par défaut) exclu par le réglage : elle reste joignable.
            Assert.True(first.Session.RemoteControl);
            fixture.Manager.SleepIdleSessions();
            Assert.NotNull(fixture.Manager.Find(first.Session));
            skipRemoteControl = false;
            fixture.Manager.SleepIdleSessions();
            Assert.Null(fixture.Manager.Find(first.Session));
            Assert.Equal(SessionState.Ended, first.State);
            Assert.NotNull(fixture.Manager.Find(second.Session));
            AssertAllExited(processIds);
            fixture.Sidebar.SelectedNode = first;
            Assert.Equal("à finir", Assert.IsType<SessionView>(fixture.Host.Content).Chat.DraftMessage);
        });
    }

    [Fact]
    public void IdleSessions_UnderMemoryLimit_StayAwake_AboveIt_OldestSleepsFirst()
    {
        UiThread.Run(() =>
        {
            long used = 0;
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), sleepAfter: TimeSpan.Zero,
                sleepAboveMemory: () => 1, usedMemory: () => used);
            var first = fixture.NewSession();
            PumpUntil(() => first.State == SessionState.Idle);
            var second = fixture.NewSession();
            PumpUntil(() => second.State == SessionState.Idle);
            var third = fixture.NewSession();
            PumpUntil(() => third.State == SessionState.Idle);

            // Sous le seuil : aucune session arrêtée.
            fixture.Manager.SleepIdleSessions();
            Assert.NotNull(fixture.Manager.Find(first.Session));
            Assert.NotNull(fixture.Manager.Find(second.Session));

            // Au-dessus : la plus ancienne seulement, jusqu'à repasser sous le seuil.
            used = 2;
            fixture.Manager.SleepIdleSessions();
            Assert.Null(fixture.Manager.Find(first.Session));
            Assert.NotNull(fixture.Manager.Find(second.Session));
            Assert.NotNull(fixture.Manager.Find(third.Session));
        });
    }

    [Fact]
    public void FinishedReply_NotSeen_IsPutToSleepAndStaysUnread()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), sleepAfter: TimeSpan.Zero);
            var first = fixture.NewSession();
            PumpUntil(() => first.State == SessionState.Idle);

            // Réponse finie, fenêtre inactive : pas vue.
            var seconds = (int)Math.Ceiling((DateTimeOffset.Now - TranscriptLines.Start).TotalSeconds);
            fixture.WriteTranscript(first.Session, TranscriptLines.Prompt("Bonjour", seconds),
                TranscriptLines.Assistant("end_turn", 50_000, seconds));
            PumpUntil(() => first.State == SessionState.Finished);

            // Une autre session affichée : la première est mise en veille, sa réponse reste à lire.
            var second = fixture.NewSession();
            PumpUntil(() => second.State == SessionState.Idle);
            fixture.Manager.SleepIdleSessions();
            Assert.Null(fixture.Manager.Find(first.Session));
            Assert.True(first.Session.Unread);
            Assert.Equal(SessionState.Finished, first.State);
            Assert.DoesNotContain(fixture.Node(first.Session).Actions, a => a.Header == "Mark as unread");

            // Affichée, fenêtre active : vue.
            fixture.WindowActive = true;
            fixture.Sidebar.SelectedNode = first;
            Assert.False(first.Session.Unread);
            Assert.Equal(SessionState.Ended, first.State);

            // Marquée non vue par le menu, arrêtée comme active.
            fixture.Node(first.Session).Actions.Single(a => a.Header == "Mark as unread").Command.Execute(null);
            Assert.Equal(SessionState.Finished, first.State);
            fixture.Node(second.Session).Actions.Single(a => a.Header == "Mark as unread").Command.Execute(null);
            Assert.Equal(SessionState.Finished, second.State);
            fixture.Sidebar.SelectedNode = second;
            Assert.Equal(SessionState.Idle, second.State);
        });
    }

    [Fact]
    public void Relay_GivesPermissionStateContextAndUsage()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            var node = fixture.NewSession();
            var active = fixture.Manager.Find(node.Session)!;
            var relayRoot = fixture.Store.Paths.RelayDirectory;
            var folder = RelayFiles.SessionFolder(relayRoot, RelayFiles.Key(node.Session.Id))!;

            // Variables lues par le relais, dossier de la session prêt.
            var environment = active.Connection.Spec.Environment!;
            Assert.Equal(RelayFiles.Key(node.Session.Id), environment[RelayFiles.SessionVariable]);
            Assert.Equal(relayRoot, environment[RelayFiles.RootVariable]);
            Assert.True(Directory.Exists(folder));

            // Message envoyé puis autorisation demandée : en cours, puis en attente malgré le .jsonl.
            var at = DateTimeOffset.Now;
            fixture.WriteTranscript(node.Session, TranscriptLines.Prompt("Bonjour"));
            File.AppendAllText(Path.Combine(folder, RelayFiles.EventsFileName), new RelayEvent(at, HookActivity.UserPromptSubmit).ToLine() + "\n");
            PumpUntil(() => node.State == SessionState.Running);
            File.AppendAllText(Path.Combine(folder, RelayFiles.EventsFileName), new RelayEvent(at.AddSeconds(1), HookActivity.PermissionRequest, Tool: "Bash").ToLine() + "\n");
            PumpUntil(() => node.State == SessionState.WaitingForInput);

            // Barre d'état : contexte de la session, limites du compte.
            File.WriteAllText(Path.Combine(folder, RelayFiles.StatusFileName), RelayInputs.Status);
            PumpUntil(() => node.Detail.EndsWith("Context 45%"));
            Assert.Equal(23.4, fixture.Manager.Usage.Current(DateTimeOffset.FromUnixTimeSeconds(1763000000))!.FiveHour!.Percent);

            // Outil autorisé puis exécuté : de nouveau en cours.
            File.AppendAllText(Path.Combine(folder, RelayFiles.EventsFileName), new RelayEvent(at.AddSeconds(2), HookActivity.PostToolUse, Tool: "Bash").ToLine() + "\n");
            PumpUntil(() => node.State == SessionState.Running);
        });
    }

    [Fact]
    public void Clear_FollowsTheNewTranscriptAndKeepsTheNewId()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var node = fixture.NewSession();
            var session = node.Session;
            var active = fixture.Manager.Find(session)!;
            var before = session.ClaudeSessionId;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"),
                TranscriptLines.Assistant("end_turn", 100, seconds: 2, blocks: TranscriptLines.TextBlock("Salut")));
            PumpUntil(() => active.Chat.Items.Count == 2);

            // /clear : hook SessionStart "clear" avec le nouvel identifiant, chat vidé, nouveau fichier suivi.
            var cleared = Guid.NewGuid();
            fixture.WriteSessionStart(session, "clear", cleared);
            PumpUntil(() => session.ClaudeSessionId == cleared);
            Assert.Empty(active.Chat.Items);
            Assert.Contains(cleared.ToString(), File.ReadAllText(fixture.Store.Paths.SessionsFile));
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Nouveau sujet"));
            PumpUntil(() => active.Chat.Items.Count == 1);
            Assert.Equal("Nouveau sujet", Assert.IsType<ChatPromptItem>(active.Chat.Items[0]).Text);
            Assert.NotEqual(before, fixture.Store.GetLaunchInfo(session).ClaudeSessionId);
        });
    }

    [Fact]
    public void Chat_ShowsTranscriptAndAnswersPermissions()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var node = fixture.NewSession();
            var active = fixture.Manager.Find(node.Session)!;
            var folder = RelayFiles.SessionFolder(fixture.Store.Paths.RelayDirectory, RelayFiles.Key(node.Session.Id))!;
            Assert.False(active.Chat.IsTerminalShown);
            Assert.Equal(Visibility.Hidden, active.Terminal.Visibility);

            // Lignes du .jsonl : bulle et réponse dans le chat.
            fixture.WriteTranscript(node.Session, TranscriptLines.Prompt("Bonjour"),
                TranscriptLines.Assistant("end_turn", 100, seconds: 2, blocks: TranscriptLines.TextBlock("Salut")));
            PumpUntil(() => active.Chat.Items.Count == 2);

            // Demande d'autorisation du relais : carte dans le chat, réponse écrite pour le relais.
            var request = RelayPermission.FromHookInput(RelayInputs.Permission(), "p1", DateTimeOffset.Now, Environment.ProcessId)!;
            File.WriteAllText(RelayPermission.RequestFile(folder, request.Id), request.ToJson());
            File.AppendAllText(Path.Combine(folder, RelayFiles.EventsFileName),
                new RelayEvent(DateTimeOffset.Now, HookActivity.PermissionRequest, Tool: "Bash").ToLine() + "\n");
            PumpUntil(() => active.Chat.Permissions.Count == 1);
            active.Chat.Permissions[0].AllowCommand.Execute(null);
            Assert.Equal(PermissionChoice.Allow, RelayPermission.ReadAnswer(File.ReadAllText(RelayPermission.AnswerFile(folder, "p1")))!.Choice);

            // Terminal de secours : affiché à la place du chat.
            active.Chat.ToggleViewCommand.Execute(null);
            Assert.Equal(Visibility.Visible, active.Terminal.Visibility);
            Assert.Same(active.View, fixture.Host.Content);
        });
    }

    [Fact]
    public void Resume_OpenElsewhere_IsRefused()
    {
        UiThread.Run(() =>
        {
            var claudeId = Guid.NewGuid();
            List<SessionLaunchInfo> launched = [];
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("echo HAICtor");
            }, external: new ExternalSessionDetector { CommandLines = () => [$"claude.exe --resume={claudeId}"] });
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Application");
            session.ClaudeSessionId = claudeId;
            session.NeverStarted = false;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"));

            fixture.Manager.Start(session);

            Assert.Empty(launched);
            Assert.Empty(fixture.Manager.Active);
            Assert.Contains("Application", Assert.Single(fixture.Dialogs.Errors));
        });
    }

    [Fact]
    public void ProcessExit_EndsSessionAndKeepsItsScreen()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("echo HAICTOR_FIN"));

            var node = fixture.NewSession();
            var view = Assert.IsType<SessionView>(fixture.Host.Content);

            PumpUntil(() => node.State == SessionState.Ended);
            Assert.Same(view, fixture.Host.Content);
            Assert.Empty(fixture.Manager.Active);
            Assert.Equal("Resume", node.Actions[0].Header);
        });
    }

    [Fact]
    public void MoveSession_StopsMovesHistoryAndResumesInNewFolder()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            var node = fixture.NewSession();
            var session = node.Session;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"));
            var firstProcesses = fixture.Manager.Find(session)!.Connection.Job.GetProcessIds();

            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;
            var atelier = fixture.Store.AddProject(null, "Atelier", folder);
            var environment = atelier.Environments.Single();
            fixture.Store.UpdateEnvironment(environment, "Local", new() { ["HAICTOR_ESSAI"] = "2" });
            fixture.Sidebar.Rebuild();
            var source = TranscriptLocator.Expected(fixture.ProjectsRoot, fixture.Project.Folder, session.ClaudeSessionId);
            var target = TranscriptLocator.Expected(fixture.ProjectsRoot, folder, session.ClaudeSessionId);

            // Déposée sur le projet : environnement de même nom, confirmation, arrêt, déplacement puis reprise.
            fixture.Dialogs.Answers.Enqueue(true);
            var projectNode = fixture.Sidebar.AllNodes().OfType<ProjectNode>().Single(n => n.Project == atelier);
            fixture.Sidebar.Drop(fixture.Node(session), projectNode);
            PumpUntil(() => launched[^1].WorkingDirectory == folder);

            AssertAllExited(firstProcesses);
            Assert.False(File.Exists(source));
            Assert.True(File.Exists(target));
            Assert.Equal(atelier.Id, session.ProjectId);
            Assert.Equal(environment.Id, session.EnvironmentId);
            Assert.True(launched[^1].Resume);
            Assert.Equal(folder, launched[^1].WorkingDirectory);
            Assert.Equal("2", launched[^1].EnvironmentVariables["HAICTOR_ESSAI"]);
            Assert.Same(fixture.Node(session).Environment, environment);
            Assert.NotNull(fixture.Manager.Find(session));

            // Un historique occupe déjà la place d'arrivée : message, la session reste où elle est et reprend.
            File.WriteAllText(source, "");
            Wait(fixture.Manager.Moves.MoveAsync(session, fixture.Project, fixture.Environment));
            Assert.Single(fixture.Dialogs.Errors);
            Assert.Equal(atelier.Id, session.ProjectId);
            Assert.True(File.Exists(target));
            Assert.NotNull(fixture.Manager.Find(session));
        });
    }

    [Fact]
    public void MoveSession_HistoryMovesInBackground_SessionUntouchedMeanwhile()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            }, mover: new TranscriptMover { Attempts = 200, RetryDelay = TimeSpan.FromMilliseconds(50) });
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Arrêtée");
            session.NeverStarted = false;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"));
            fixture.Sidebar.Rebuild();
            var source = TranscriptLocator.Expected(fixture.ProjectsRoot, fixture.Project.Folder, session.ClaudeSessionId);
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;
            var atelier = fixture.Store.AddProject(null, "Atelier", folder);
            Task move;

            // Historique encore ouvert ailleurs : le déplacement attend hors du fil de l'interface, qui reste libre.
            using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                move = fixture.Manager.Moves.MoveAsync(session, atelier, atelier.Environments.Single());
                Assert.False(move.IsCompleted);
                Assert.True(fixture.Manager.Moves.IsMoving(session));
                // Reprise demandée pendant le déplacement : refusée.
                fixture.Node(session).Actions.Single(a => a.Header == "Resume").Command.Execute(null);
                Assert.Null(fixture.Manager.Find(session));
                Assert.Empty(launched);
            }

            Wait(move);
            Assert.False(fixture.Manager.Moves.IsMoving(session));
            Assert.True(File.Exists(TranscriptLocator.Expected(fixture.ProjectsRoot, folder, session.ClaudeSessionId)));
            Assert.Equal(atelier.Id, session.ProjectId);
            fixture.Node(session).Actions.Single(a => a.Header == "Resume").Command.Execute(null);
            Assert.Equal(folder, Assert.Single(launched).WorkingDirectory);
        });
    }

    [Fact]
    public void ChangeFolder_MovesStorageAndStoppedSessionsAtOnce()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("echo HAICtor"));
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Arrêtée");
            session.NeverStarted = false;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"));
            var memory = Directory.CreateDirectory(System.IO.Path.Combine(fixture.TranscriptFolder, "memory")).FullName;
            File.WriteAllText(System.IO.Path.Combine(memory, "MEMORY.md"), "note");
            var oldStorage = fixture.TranscriptFolder;
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;

            Wait(fixture.Manager.Moves.ChangeFolderAsync(fixture.Project, folder));

            var newStorage = TranscriptLocator.StorageFolder(fixture.ProjectsRoot, folder);
            Assert.True(File.Exists(TranscriptLocator.Expected(fixture.ProjectsRoot, folder, session.ClaudeSessionId)));
            Assert.True(File.Exists(System.IO.Path.Combine(newStorage, "memory", "MEMORY.md")));
            Assert.False(Directory.Exists(oldStorage));
            Assert.Null(session.PendingMoveFrom);
            Assert.Empty(fixture.Dialogs.Errors);
        });
    }

    [Fact]
    public void ChangeFolder_RunningSession_MovesAtClaudesPause()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            var node = fixture.NewSession();
            var session = node.Session;
            PumpUntil(() => node.State == SessionState.Idle);
            var seconds = (int)Math.Ceiling((DateTimeOffset.Now - TranscriptLines.Start).TotalSeconds);
            string[] turn = [TranscriptLines.Prompt("Bonjour", seconds), TranscriptLines.Assistant(null, 50_000, seconds)];
            fixture.WriteTranscript(session, turn);
            PumpUntil(() => node.State == SessionState.Running);
            var source = TranscriptLocator.Expected(fixture.ProjectsRoot, fixture.Project.Folder, session.ClaudeSessionId);
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;
            var target = TranscriptLocator.Expected(fixture.ProjectsRoot, folder, session.ClaudeSessionId);

            // L'agent travaille : l'historique reste, la session est prévenue par son bandeau.
            Wait(fixture.Manager.Moves.ChangeFolderAsync(fixture.Project, folder));
            var active = fixture.Manager.Find(session)!;
            Assert.True(File.Exists(source));
            Assert.Equal(folder, active.Controls.PendingMoveTo);
            Assert.NotNull(session.PendingMoveFrom);

            // Fin de la réponse : arrêt, déplacement puis reprise dans le nouveau dossier, sans message à Claude.
            var processes = active.Connection.Job.GetProcessIds();
            // Claude Code écrit toujours dans l'ancien dossier (celui du projet a changé).
            File.WriteAllText(source, string.Join("\n", [.. turn, TranscriptLines.Assistant("end_turn", 50_000, seconds + 1)]) + "\n");
            PumpUntil(() => File.Exists(target) && fixture.Manager.Find(session) is { } moved && moved != active);
            AssertAllExited(processes);
            Assert.False(File.Exists(source));
            Assert.Null(session.PendingMoveFrom);
            Assert.Equal(folder, launched[^1].WorkingDirectory);
            Assert.True(launched[^1].Resume);
            Assert.Null(fixture.Manager.Find(session)!.Controls.PendingMoveTo);
        });
    }

    [Fact]
    public void ChangeFolder_MoveNow_StopsAfterConfirmation()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            var node = fixture.NewSession();
            var session = node.Session;
            PumpUntil(() => node.State == SessionState.Idle);
            var seconds = (int)Math.Ceiling((DateTimeOffset.Now - TranscriptLines.Start).TotalSeconds);
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour", seconds), TranscriptLines.Assistant(null, 50_000, seconds));
            PumpUntil(() => node.State == SessionState.Running);
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;
            Wait(fixture.Manager.Moves.ChangeFolderAsync(fixture.Project, folder));
            var active = fixture.Manager.Find(session)!;

            // Refusé : rien ne bouge.
            fixture.Dialogs.Answers.Enqueue(false);
            active.Controls.MoveNowCommand.Execute(null);
            Assert.Same(active, fixture.Manager.Find(session));
            Assert.NotNull(session.PendingMoveFrom);

            fixture.Dialogs.Answers.Enqueue(true);
            active.Controls.MoveNowCommand.Execute(null);
            PumpUntil(() => session.PendingMoveFrom is null && fixture.Manager.Find(session) is { } moved && moved != active);
            Assert.True(File.Exists(TranscriptLocator.Expected(fixture.ProjectsRoot, folder, session.ClaudeSessionId)));
            Assert.Null(session.PendingMoveFrom);
            Assert.Equal(folder, launched[^1].WorkingDirectory);
        });
    }

    [Fact]
    public void PendingMove_LeftAtClosing_IsDoneAtNextStartup()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("echo HAICtor"));
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "En attente");
            session.NeverStarted = false;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"));
            var oldFolder = fixture.Project.Folder;
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;
            // Changement enregistré sans déplacement (HAICtor fermé avant la pause de Claude).
            fixture.Store.ChangeFolder(fixture.Project, folder);
            Assert.Equal(oldFolder, session.PendingMoveFrom);

            Wait(fixture.Manager.Moves.ProcessPendingMovesAsync());

            Assert.True(File.Exists(TranscriptLocator.Expected(fixture.ProjectsRoot, folder, session.ClaudeSessionId)));
            Assert.Null(session.PendingMoveFrom);
        });
    }

    [Fact]
    public void PendingMove_OpenElsewhere_StaysWithMessage()
    {
        UiThread.Run(() =>
        {
            var claudeId = Guid.NewGuid();
            using var fixture = new Fixture(_ => Command("echo HAICtor"),
                external: new ExternalSessionDetector { CommandLines = () => [$"claude.exe --resume={claudeId}"] });
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Ailleurs");
            session.ClaudeSessionId = claudeId;
            session.NeverStarted = false;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"));
            var source = TranscriptLocator.Expected(fixture.ProjectsRoot, fixture.Project.Folder, claudeId);
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(fixture.ProjectsRoot, "..", "atelier")).FullName;

            Wait(fixture.Manager.Moves.ChangeFolderAsync(fixture.Project, folder));

            Assert.True(File.Exists(source));
            Assert.NotNull(session.PendingMoveFrom);
            Assert.Contains("Ailleurs", Assert.Single(fixture.Dialogs.Errors));
        });
    }

    [Fact]
    public void BackgroundCompaction_SwitchesToNewSessionThatReceivesTheSummary()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            string? transcriptFolder = null;
            // Faux /compact : la ligne de résumé est ajoutée à la copie reprise.
            var claude = new FakeBackgroundClaude((request, _) =>
            {
                var copy = System.IO.Path.Combine(transcriptFolder!, FakeBackgroundClaude.CopyId(request) + ".jsonl");
                File.AppendAllText(copy, FakeBackgroundClaude.SummaryLine("HAICTOR_RESUME_FAUX") + "\n");
                return Task.FromResult(new BackgroundClaudeResult(0, "", ""));
            });
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return FakeClaude(info);
            }, claude);
            transcriptFolder = fixture.TranscriptFolder;
            var node = fixture.NewSession();
            var session = node.Session;
            fixture.Store.Rename(session, "Chantier");
            var old = fixture.Manager.Find(session)!;
            PumpUntil(() => old.Connection.Job.GetProcessIds().Count >= 1);
            var oldProcesses = old.Connection.Job.GetProcessIds();
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"), TranscriptLines.Assistant("end_turn", 50_000));
            var oldClaudeId = session.ClaudeSessionId;
            fixture.WriteSessionStart(session, "startup");
            PumpUntil(() => old.IsInputReady && old.Chat.Items.OfType<ChatPromptItem>().Any());
            old.Chat.SetDraft("en cours de saisie");

            // Bouton Compacter : rien n'est tapé dans le terminal, le résumé est fait à part, sans bandeau. Résumé
            // prêt, la session reste telle quelle jusqu'au message suivant tapé dans HAICtor, qui la fait basculer sur
            // place : ses processus sont tués, le résumé est écrit dans son .jsonl comme un /compact, Claude Code est
            // repris sous le même identifiant (le groupe d'onglets Chrome lui reste lié) et reçoit le message seul.
            fixture.Manager.Bar.Current!.CompactCommand.Execute(null);
            var compaction = old.Controls.Compaction!;
            Assert.False(old.Controls.CanCompact);
            Assert.False(compaction.IsBannerVisible);
            PumpUntil(() => compaction.State == CompactionState.Ready);
            Assert.Same(old, fixture.Manager.Find(session));
            fixture.WriteHook(session, new RelayEvent(DateTimeOffset.Now, HookActivity.Stop));
            PumpUntil(() => old.Activity.State is SessionState.Idle or SessionState.Finished);
            old.Chat.SendCommand.Execute(null);
            PumpUntil(() => fixture.Manager.Find(session) is { } current && current != old);
            var request = Assert.Single(claude.Requests);
            Assert.Equal(fixture.Project.Folder, request.WorkingDirectory);
            Assert.Equal("1", request.Environment["HAICTOR_ESSAI"]);
            Assert.NotEqual(oldClaudeId.ToString("D"), FakeBackgroundClaude.CopyId(request));
            Assert.Equal("Chantier", session.Name);
            Assert.False(session.IsArchived);
            Assert.Equal(oldClaudeId, session.ClaudeSessionId);
            Assert.DoesNotContain(fixture.Store.Sessions, s => s.IsArchived);
            Assert.Empty(session.EarlierClaudeSessionIds);
            Assert.Empty(fixture.Dialogs.Errors);
            Assert.True(launched[^1].Resume);
            Assert.Equal(oldClaudeId, launched[^1].ClaudeSessionId);
            AssertAllExited(oldProcesses);
            var active = fixture.Manager.Find(session)!;
            Assert.Same(active.View, fixture.Host.Content);
            Assert.Same(active.Controls, fixture.Manager.Bar.Current);
            Assert.Equal("", active.Chat.DraftMessage ?? "");
            // Le fil relu du .jsonl : la conversation d'avant, puis le résumé écrit par la bascule.
            PumpUntil(() => active.Chat.Items.OfType<ChatSummaryItem>().Any());
            Assert.Equal("Bonjour", active.Chat.Items.OfType<ChatPromptItem>().First().Text);
            Assert.Contains("HAICTOR_RESUME_FAUX", active.Chat.Items.OfType<ChatSummaryItem>().Single().Text);

            // Claude Code prêt (hook SessionStart et invite) : le message seul lui est envoyé.
            fixture.WriteSessionStart(session, "resume");
            PumpUntil(() => ScreenText(active.Terminal).Contains("recu:encoursdesaisie"));
            Assert.DoesNotContain("HAICTOR_RESUME_FAUX", ScreenText(active.Terminal));
        });
    }

    /// <summary>
    /// Cas du 16/11/2026 : session à 1 million de jetons dont le .jsonl ne le dit pas (145 804 jetons estimés sur
    /// 200 000, soit 73 %, pour 15 % mesurés). Le compactage automatique attend la barre d'état, porte sur la session
    /// dont le contexte a atteint le seuil, copie son historique dans son dossier, et sa bascule la suit, même quand
    /// une autre session est affichée.
    /// </summary>
    [Fact]
    public void AutoCompaction_UsesMeasuredContext_AndStaysWithItsSession()
    {
        UiThread.Run(() =>
        {
            string? transcriptFolder = null;
            var copyInFolder = false;
            var claude = new FakeBackgroundClaude((request, _) =>
            {
                var copy = System.IO.Path.Combine(transcriptFolder!, FakeBackgroundClaude.CopyId(request) + ".jsonl");
                copyInFolder = File.Exists(copy);
                File.AppendAllText(copy, FakeBackgroundClaude.SummaryLine("HAICTOR_RESUME_FAUX") + "\n");
                return Task.FromResult(new BackgroundClaudeResult(0, "", ""));
            });
            using var fixture = new Fixture(FakeClaude, claude, autoCompact: new AutoCompactSettings(true, 70));
            transcriptFolder = fixture.TranscriptFolder;
            var first = fixture.NewSession().Session;
            fixture.Store.Rename(first, "Chantier");
            var second = fixture.NewSession().Session;
            var compacting = fixture.Manager.Find(first)!;
            var other = fixture.Manager.Find(second)!;

            // Estimation du .jsonl au-dessus du seuil : pas de compactage.
            fixture.WriteTranscript(first, TranscriptLines.Prompt("Bonjour"), TranscriptLines.Assistant("end_turn", 145_804));
            PumpUntil(() => compacting.Controls.ContextPercent is not null);
            Assert.Equal(72.9, compacting.Controls.ContextPercent!.Value, 1);
            Assert.Equal(CompactionState.Idle, compacting.Controls.Compaction!.State);

            // Contexte mesuré au-dessus du seuil : compactage de cette session, copie dans son dossier.
            var relay = RelayFiles.SessionFolder(fixture.Store.Paths.RelayDirectory, RelayFiles.Key(first.Id))!;
            File.WriteAllText(Path.Combine(relay, RelayFiles.StatusFileName), RelayInputs.Status.Replace("45.4", "75"));
            // Résumé prêt : la session attend le message suivant, puis bascule sur place. L'autre continue et reste affichée.
            PumpUntil(() => compacting.Controls.Compaction!.State == CompactionState.Ready);
            Assert.Same(compacting, fixture.Manager.Find(first));
            fixture.WriteSessionStart(first, "startup");
            // Nom envoyé à Claude Code (/rename), puis fin de tour : sans elle, la commande compterait comme du travail
            // pendant SessionActivity.PromptAcknowledgeDelay (10 s).
            PumpUntil(() => ScreenText(compacting.Terminal).Contains("recu:/renameChantier"));
            fixture.WriteHook(first, new RelayEvent(DateTimeOffset.Now, HookActivity.Stop));
            PumpUntil(() => compacting.IsInputReady && compacting.Activity.Hooks?.State is SessionState.Idle or SessionState.Finished
                && compacting.Activity.State is SessionState.Idle or SessionState.Finished);
            compacting.Chat.SetDraft("Suite");
            compacting.Chat.SendCommand.Execute(null);
            PumpUntil(() => fixture.Manager.Find(first) is { } current && current != compacting);
            var request = Assert.Single(claude.Requests);
            Assert.True(copyInFolder);
            Assert.Equal(fixture.Project.Folder, request.WorkingDirectory);
            Assert.Equal(CompactionState.Idle, other.Controls.Compaction!.State);
            Assert.Same(other.Controls, fixture.Manager.Bar.Current);
            Assert.Same(other.View, fixture.Host.Content);
            Assert.Same(other, fixture.Manager.ShownSession);
            Assert.NotSame(compacting, fixture.Manager.Find(first));
            Assert.NotNull(fixture.Manager.Find(first));
            Assert.Same(other, fixture.Manager.Find(second));
        });
    }

    [Fact]
    public void StartFailure_ShowsErrorAndStaysEnded()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => new TerminalLaunchSpec("haictor-inexistant.exe", []));

            var node = fixture.NewSession();

            Assert.Single(fixture.Dialogs.Errors);
            Assert.Equal(SessionState.Ended, node.State);
            var view = Assert.IsType<SessionView>(fixture.Host.Content);
            Assert.Null(view.Terminal);
            Assert.True(view.Chat.IsEnded);
            Assert.Empty(fixture.Manager.Active);

            // Message saisi : nouvel échec, il reste dans la saisie.
            view.Chat.Draft = "Bonjour";
            view.Chat.SendCommand.Execute(null);
            Assert.Equal(2, fixture.Dialogs.Errors.Count);
            Assert.Equal("Bonjour", Assert.IsType<SessionView>(fixture.Host.Content).Chat.Draft);
            Assert.Empty(fixture.Manager.Active);
        });
    }

    [Fact]
    public void StoppedSession_ShowsHistoryAndFirstMessageResumesIt()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return FakeClaude(info);
            });
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Ancienne");
            session.NeverStarted = false;
            fixture.WriteTranscript(session, TranscriptLines.Prompt("Bonjour"),
                TranscriptLines.Assistant("end_turn", 100, seconds: 2, blocks: TranscriptLines.TextBlock("Salut")));
            fixture.Sidebar.Rebuild();

            // Sélectionnée sans tourner : historique dans le chat, sans terminal ni processus.
            fixture.Sidebar.SelectedNode = fixture.Node(session);
            var history = Assert.IsType<SessionView>(fixture.Host.Content);
            Assert.Null(history.Terminal);
            Assert.True(history.Chat.IsEnded);
            PumpUntil(() => history.Chat.Items.Count == 2);
            Assert.Empty(launched);
            Assert.Empty(fixture.Manager.Active);

            // Premier message : reprise par --resume, indicateur de démarrage, le message attend Claude Code.
            history.Chat.Draft = "HAICTOR_PREMIER_MESSAGE";
            history.Chat.SendCommand.Execute(null);
            Assert.True(Assert.Single(launched).Resume);
            Assert.Equal(session.ClaudeSessionId, launched[0].ClaudeSessionId);
            var active = fixture.Manager.Find(session)!;
            Assert.Same(active.View, fixture.Host.Content);
            Assert.True(active.Chat.IsStarting);
            Assert.False(active.Chat.IsEnded);
            Assert.Equal("", history.Chat.Draft);
            // Historique relu, puis le message en bulle provisoire jusqu'à ce que Claude Code l'écrive.
            PumpUntil(() => active.Chat.Items.Count == 3);
            Assert.Equal(HAICtor.Core.Chat.ChatViewModel.WaitingStatus, Assert.IsType<HAICtor.Core.Chat.ChatPromptItem>(active.Chat.Items[^1]).Status);

            // Hook SessionStart reçu avant l'invite : le message attend qu'elle lise le clavier, puis il est reçu.
            fixture.WriteSessionStart(session, "resume");
            PumpUntil(() => ScreenText(active.Terminal).Contains("recu:HAICTOR_PREMIER_MESSAGE"));
            Assert.False(active.Chat.IsStarting);
        });
    }

    [Fact]
    public void NewSession_MessageTypedDuringStartupWaitsForClaudeCode()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(FakeClaude);
            var session = fixture.NewSession().Session;
            var active = fixture.Manager.Find(session)!;

            // Message envoyé aussitôt : tapé maintenant, il serait perdu ; il attend, la saisie se vide.
            active.Chat.Draft = "HAICTOR_PREMIER_MESSAGE";
            active.Chat.SendCommand.Execute(null);
            Assert.True(active.Chat.IsStarting);
            Assert.Equal("", active.Chat.Draft);

            // Invite prête sans hook SessionStart : il attend encore.
            PumpUntil(() => active.IsInputReady);
            Assert.True(active.Chat.IsStarting);

            fixture.WriteSessionStart(session, "startup");
            PumpUntil(() => ScreenText(active.Terminal).Contains("recu:HAICTOR_PREMIER_MESSAGE"));
            Assert.False(active.Chat.IsStarting);
        });
    }

    [Fact]
    public void NeverStartedSession_ShowsEmptyChatAndStartsWithoutResume()
    {
        UiThread.Run(() =>
        {
            var launched = new List<SessionLaunchInfo>();
            using var fixture = new Fixture(info =>
            {
                launched.Add(info);
                return Command("ping -n 60 127.0.0.1");
            });
            var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Neuve");
            fixture.Sidebar.Rebuild();

            fixture.Sidebar.SelectedNode = fixture.Node(session);
            var history = Assert.IsType<SessionView>(fixture.Host.Content);
            Assert.True(history.Chat.IsEnded);
            Assert.Empty(history.Chat.Items);

            history.Chat.Draft = "Bonjour";
            history.Chat.SendCommand.Execute(null);
            Assert.False(Assert.Single(launched).Resume);
            Assert.Same(fixture.Manager.Find(session)!.View, fixture.Host.Content);

            // Plus rien de sélectionné : texte d'attente.
            fixture.Sidebar.SelectedNode = null;
            Assert.Same(fixture.Placeholder, fixture.Host.Content);
        });
    }

    [Fact]
    public void StoppedSession_KeepsUnsentDraftWhenAnotherIsShown()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"));
            var first = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Première");
            var second = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Seconde");
            fixture.Sidebar.Rebuild();

            // Saisie laissée sans l'envoyer : elle revient avec la session.
            fixture.Sidebar.SelectedNode = fixture.Node(first);
            Assert.IsType<SessionView>(fixture.Host.Content).Chat.Draft = "À envoyer plus tard";
            fixture.Sidebar.SelectedNode = fixture.Node(second);
            Assert.Equal("", Assert.IsType<SessionView>(fixture.Host.Content).Chat.Draft);
            fixture.Sidebar.SelectedNode = fixture.Node(first);
            Assert.Equal("À envoyer plus tard", Assert.IsType<SessionView>(fixture.Host.Content).Chat.Draft);

            // Lancée sans message : la saisie passe dans son chat.
            fixture.Manager.Start(first);
            Assert.Equal("À envoyer plus tard", fixture.Manager.Find(first)!.Chat.Draft);

            // Lancée par le message saisi : il ne revient pas dans la saisie.
            fixture.Sidebar.SelectedNode = fixture.Node(second);
            var history = Assert.IsType<SessionView>(fixture.Host.Content);
            history.Chat.Draft = "Bonjour";
            history.Chat.SendCommand.Execute(null);
            Assert.Equal("", fixture.Manager.Find(second)!.Chat.Draft);
        });
    }

    [Fact]
    public void Titles_FollowClaudeCode_AndChosenNameReachesIt()
    {
        UiThread.Run(() =>
        {
            using var fixture = new Fixture(FakeClaude);
            // Démarrage de HAICtor : la session au nom automatique prend le titre de son fichier .jsonl.
            var stopped = fixture.Store.AddSession(fixture.Project, fixture.Environment, "Session du 16/11/2026 08:32", nameChosen: false);
            stopped.NeverStarted = false;
            fixture.WriteTranscript(stopped, TranscriptLines.Prompt("Bonjour"), TranscriptLines.AiTitle("Calcul"));
            var restarted = new SessionManager(new ContentControl(), fixture.Store, fixture.Sidebar, fixture.Theme, fixture.Dialogs,
                FakeClaude, fixture.ProjectsRoot);
            PumpUntil(() => stopped.Name == "Calcul");
            Assert.False(stopped.NameChosen);
            restarted.Dispose();

            // Session arrêtée renommée : ligne custom-title ajoutée, comme /rename.
            fixture.Store.Rename(stopped, "Réglage");
            Assert.Equal("Réglage", TranscriptTitle.Read(
                System.IO.Path.Combine(fixture.TranscriptFolder, TranscriptLocator.FileName(stopped.ClaudeSessionId))));

            // Session renommée pendant son démarrage : /rename dès que Claude Code lit le clavier (espaces perdus hors fenêtre).
            var running = fixture.NewSession().Session;
            fixture.Store.Rename(running, "Mon nom");
            var active = fixture.Manager.Find(running)!;
            PumpUntil(() => ScreenText(active.Terminal).Contains("recu:/renameMonnom"));
        });
    }
}
