using System.Text;
using System.Windows;
using System.Windows.Controls;
using HAICtor.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Providers;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;
using HAICtor.Notifications;
using HAICtor.Sessions;

namespace HAICtor.Tests;

/// <summary>
/// Sessions Mistral de la zone centrale (mise en veille, reprise après une mise à jour, notifications), avec un script
/// PowerShell qui répond en ACP à la place de vibe-acp.
/// </summary>
public sealed partial class SessionManagerTests
{
    /// <summary>
    /// Faux vibe-acp : répond aussitôt à toutes les demandes, et demande une autorisation pendant un tour dont le message
    /// contient "autorise". Chaque message reçu est noté dans messages.txt, à côté de lui.
    /// </summary>
    private sealed class FakeVibe : IDisposable
    {
        private const string Script = """
            $messages = Join-Path $PSScriptRoot 'messages.txt'
            function Send($value) { [Console]::Out.WriteLine(($value | ConvertTo-Json -Compress -Depth 9)); [Console]::Out.Flush() }
            while ($null -ne ($line = [Console]::In.ReadLine())) {
                $message = $line | ConvertFrom-Json
                if (-not $message.method) { Send @{ jsonrpc = '2.0'; id = $turn; result = @{ stopReason = 'end_turn' } }; continue }
                if ($null -eq $message.id) { continue }
                $result = @{}
                if ($message.method -eq 'session/new') { $result = @{ sessionId = 'nouvelle' } }
                if ($message.method -eq 'session/prompt') {
                    $text = $message.params.prompt[0].text
                    Add-Content -LiteralPath $messages -Value $text -Encoding UTF8
                    if ($text -like '*autorise*') {
                        $turn = $message.id
                        Send @{ jsonrpc = '2.0'; id = 900; method = 'session/request_permission'; params = @{
                            sessionId = $message.params.sessionId; toolCall = @{ toolCallId = 'outil' }
                            options = @(@{ optionId = 'oui'; name = 'Oui'; kind = 'allow_once' }) } }
                        continue
                    }
                    $result = @{ stopReason = 'end_turn' }
                }
                Send @{ jsonrpc = '2.0'; id = $message.id; result = $result }
            }
            """;

        private readonly TempDirectory _temp = new();

        public FakeVibe()
        {
            File.WriteAllText(Path.Combine(_temp.Path, "vibe.ps1"), Script, new UTF8Encoding(true));
            Executable = Path.Combine(_temp.Path, "vibe-acp.cmd");
            File.WriteAllText(Executable,
                "@powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0vibe.ps1\"\r\n", Encoding.ASCII);
        }

        public string Executable { get; }

        public string Messages => Path.Combine(_temp.Path, "messages.txt") is var path && File.Exists(path) ? File.ReadAllText(path) : "";

        public void Dispose() => _temp.Dispose();
    }

    /// <summary>Session Mistral déjà lancée une fois, dont HAICtor garde le fil, relancée puis ouverte.</summary>
    private static VibeSession StartMistral(Fixture fixture, string name)
    {
        var session = AddMistral(fixture, name);
        fixture.Manager.Start(session);
        var vibe = Assert.IsType<VibeSession>(fixture.Manager.FindRunning(session));
        PumpUntil(() => vibe.IsAtRest);
        return vibe;
    }

    private static Session AddMistral(Fixture fixture, string name)
    {
        var session = fixture.Store.AddSession(fixture.Project, fixture.Environment, name);
        session.Provider = SessionProvider.Mistral;
        session.NeverStarted = false;
        session.VibeSessionId = "vibe-" + name;
        new AgentThreads(fixture.Store.Paths.VibeThreadsDirectory).Save(session.VibeSessionId, []);
        fixture.Sidebar.Rebuild();
        return session;
    }

    [Fact]
    public void IdleMistralSession_IsPutToSleepWithItsDraft_ThenResumed()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeVibe();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), sleepAfter: TimeSpan.Zero,
                sleepSkipsRemoteControl: () => true, vibeAcp: () => agent.Executable);
            var first = StartMistral(fixture, "a");
            var processIds = first.ProcessIds;
            first.Chat.SetDraft("à finir");

            // Affichée : jamais mise en veille.
            fixture.Manager.SleepIdleSessions();
            Assert.NotNull(fixture.Manager.FindRunning(first.Session));

            // Une autre affichée : arrêtée, même avec les sessions en Remote Control exclues (propre à Claude).
            var second = StartMistral(fixture, "b");
            fixture.Manager.SleepIdleSessions();
            Assert.Null(fixture.Manager.FindRunning(first.Session));
            Assert.NotNull(fixture.Manager.FindRunning(second.Session));
            Assert.Equal(SessionState.Ended, first.Session.State);
            AssertAllExited(processIds);

            // Sélectionnée : fil gardé et saisie remise, Vibe n'est pas relancé avant un message.
            fixture.Sidebar.SelectedNode = fixture.Node(first.Session);
            Assert.Null(fixture.Manager.FindRunning(first.Session));
            Assert.Equal("à finir", Assert.IsType<SessionView>(fixture.Host.Content).Chat.DraftMessage);
            fixture.Manager.Start(first.Session);
            var resumed = Assert.IsType<VibeSession>(fixture.Manager.FindRunning(first.Session));
            PumpUntil(() => resumed.IsAtRest);
            Assert.Equal("vibe-a", resumed.Agent.SessionId);
            Assert.Equal("à finir", resumed.Chat.DraftMessage);
        });
    }

    [Fact]
    public void MistralSession_WaitingForPermission_StaysAwakeAndIsAskedAgainAfterUpdate()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeVibe();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), sleepAfter: TimeSpan.Zero, vibeAcp: () => agent.Executable);
            var asking = StartMistral(fixture, "a");
            var idle = StartMistral(fixture, "b");
            idle.Chat.SetDraft("Brouillon");
            _ = asking.SendTextAsync("autorise", submit: true);
            PumpUntil(() => asking.Session.State == SessionState.WaitingForInput);
            fixture.Manager.SleepIdleSessions();
            Assert.NotNull(fixture.Manager.FindRunning(asking.Session));

            fixture.Manager.KeepForRestart();
            fixture.Manager.Dispose();
            var reloaded = new WorkspaceStore(fixture.Store.Paths).Sessions;
            Assert.True(reloaded.Single(s => s.Id == asking.Session.Id).AskAgainAtStartup);
            Assert.False(reloaded.Single(s => s.Id == idle.Session.Id).AskAgainAtStartup);
            Assert.Equal("Brouillon", reloaded.Single(s => s.Id == idle.Session.Id).UnsentDraft);

            // Démarrage suivant : seule la session en attente est relancée, avec le message qui fait reposer la question.
            using var restarted = new SessionManager(new ContentControl { Content = new TextBlock() }, fixture.Store, fixture.Sidebar,
                fixture.Theme, fixture.Dialogs, projectsRoot: fixture.ProjectsRoot) { VibeAcp = () => agent.Executable };
            restarted.AskAgainAfterUpdate();
            Assert.NotNull(restarted.FindRunning(asking.Session));
            Assert.Null(restarted.FindRunning(idle.Session));
            PumpUntil(() => agent.Messages.Contains("HAICtor has just restarted"));
        });
    }

    [Fact]
    public void MistralSession_NotifiesPermissionThenEndOfTurn()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeVibe();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), vibeAcp: () => agent.Executable);
            var clock = new ChatViewModelTests.TestClock(DateTimeOffset.UnixEpoch);
            var display = new FakeDisplay();
            using var notifications = new WaitingNotifications(fixture.Manager, fixture.Sidebar, new AppSettings { NotifyWhenSessionWaits = true },
                new Window(), display, new SilentSpeech(), clock);
            void Flush()
            {
                clock.Advance(WaitingNotifier.MaxDelay);
                notifications.Flush();
            }

            // Ouverture d'une session reprise : rien à signaler.
            var vibe = StartMistral(fixture, "a");
            Flush();
            Assert.Empty(display.Shown);

            _ = vibe.SendTextAsync("autorise", submit: true);
            PumpUntil(() => vibe.Session.State == SessionState.WaitingForInput);
            Flush();
            Assert.Equal(WaitReason.Permission, Assert.Single(Assert.Single(display.Shown).Items).Reason);

            vibe.Agent.Answer(vibe.Agent.Permissions.Single(), Core.Relay.PermissionChoice.Allow);
            PumpUntil(() => vibe.Session.State == SessionState.Finished);
            Flush();
            Assert.Equal(WaitReason.Finished, Assert.Single(display.Shown[1].Items).Reason);
            Assert.True(vibe.Session.Unread);

            // Vue, puis marquée non vue par le menu.
            fixture.WindowActive = true;
            fixture.Manager.OnWindowActivated();
            Assert.Equal(SessionState.Idle, vibe.Session.State);
            fixture.Sidebar.SetUnread(vibe.Session, true);
            Assert.Equal(SessionState.Finished, vibe.Session.State);
        });
    }

    private sealed class FakeDisplay : INotificationDisplay
    {
        public List<WaitingAlert> Shown { get; } = [];

        public event EventHandler<Guid>? Clicked { add { } remove { } }

        public void Show(WaitingAlert alert) => Shown.Add(alert);

        public void Withdraw()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class SilentSpeech : ISpeech
    {
        public void Speak(string text, Action done) => done();

        public void Stop()
        {
        }
    }
}
