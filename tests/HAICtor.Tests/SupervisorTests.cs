using System.Text.Json;
using HAICtor.Core.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Providers.Codex;
using HAICtor.Core.Supervision;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>Superviseur vocal : outils et garde-fous, surveillance locale, cycle de la conversation.</summary>
public sealed class SupervisorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    private readonly ChatViewModelTests.TestClock _clock = new(Now);
    private readonly FakeHost _host = new();
    private readonly SupervisorMemory _memory = new(null);
    private readonly SupervisorWatcher _watcher;
    private readonly SupervisorTools _tools;
    private readonly List<string> _notices = [];
    private SupervisorActionLevel _level = SupervisorActionLevel.Transmit;
    private SupervisorInterruptLevel _interrupt = SupervisorInterruptLevel.Important;
    private int _calls;

    public SupervisorTests()
    {
        _watcher = new SupervisorWatcher(_host, _memory, () => _level, () => _interrupt, _clock);
        _watcher.Notice += _notices.Add;
        _tools = new SupervisorTools(_host, _memory, _watcher, () => _level, _clock);
    }

    private Task<SupervisorAnswer> CallAsync(string tool, object? arguments = null, string? id = null) =>
        _tools.ExecuteAsync(new SupervisorCall(id ?? $"c{_calls++}", tool, JsonSerializer.SerializeToElement(arguments ?? new { })));

    [Fact]
    public async Task Waiting_sessions_come_first()
    {
        _host.Add("Export", SessionState.Running);
        _host.Add("Chariot", SessionState.WaitingForInput, new PendingRequest("q1", PendingKind.Question, "Quel axe ?", ""));
        _host.Add("Vieille", SessionState.Ended);
        var lines = (await CallAsync("list_sessions")).Text.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("Chariot", lines[0]);
        Assert.Contains("Quel axe ?", lines[0]);
        Assert.Contains("Export", lines[1]);
    }

    [Fact]
    public async Task Message_is_sent_once()
    {
        _host.Add("Chariot", SessionState.Idle);
        Assert.True((await CallAsync("send_message", new { session = "chariot", text = "Continue" }, "a")).Success);
        await CallAsync("send_message", new { session = "chariot", text = "Continue" }, "a");
        await CallAsync("send_message", new { session = "chariot", text = "Continue" }, "b");
        Assert.Equal(["Chariot: Continue"], _host.Sent);
        _clock.Advance(SupervisorTools.RepeatWindow + TimeSpan.FromSeconds(1));
        await CallAsync("send_message", new { session = "chariot", text = "Continue" }, "c");
        Assert.Equal(2, _host.Sent.Count);
    }

    [Fact]
    public async Task Same_name_twice_asks_which_one()
    {
        _host.Add("Chariot", SessionState.Idle, project: "NEMA");
        _host.Add("Chariot", SessionState.Idle, project: "FANTA");
        var answer = await CallAsync("send_message", new { session = "Chariot", text = "Continue" });
        Assert.False(answer.Success);
        Assert.Contains("NEMA", answer.Text);
        Assert.Contains("FANTA", answer.Text);
        Assert.Empty(_host.Sent);
    }

    [Fact]
    public async Task Archived_session_is_read_but_never_commanded()
    {
        _host.Add("Ancienne", SessionState.Ended, archived: true);
        Assert.True((await CallAsync("read_session", new { session = "Ancienne" })).Success);
        Assert.False((await CallAsync("send_message", new { session = "Ancienne", text = "Continue" })).Success);
    }

    [Fact]
    public async Task Inform_level_only_prepares()
    {
        _level = SupervisorActionLevel.Inform;
        _host.Add("Chariot", SessionState.Idle);
        var answer = await CallAsync("send_message", new { session = "Chariot", text = "Continue" });
        Assert.Contains("Not sent", answer.Text);
        Assert.Equal(["Chariot: Continue"], _host.Prepared);
        Assert.Empty(_host.Sent);
        _host.CanPrepare = false;
        Assert.False((await CallAsync("send_message", new { session = "Chariot", text = "Autre" })).Success);
        Assert.False((await CallAsync("open_session", new { project = "NEMA", title = "T", prompt = "P" })).Success);
        Assert.Empty(_host.Opened);
    }

    [Fact]
    public async Task Question_is_answered_by_its_request()
    {
        _host.Add("Chariot", SessionState.WaitingForInput, new PendingRequest("q1", PendingKind.Question, "Quel axe ?", ""));
        Assert.False((await CallAsync("send_message", new { session = "Chariot", text = "Z" })).Success);
        Assert.False((await CallAsync("send_message", new { session = "Chariot", text = "Z", request_id = "q0" })).Success);
        Assert.True((await CallAsync("send_message", new { session = "Chariot", text = "Z", request_id = "q1" })).Success);
        Assert.Equal(["Chariot/q1: Z"], _host.Replies);
        Assert.Empty(_host.Sent);
        _host.Change("Chariot", session => session with { State = SessionState.Running, Pending = null });
        Assert.False((await CallAsync("send_message", new { session = "Chariot", text = "Y", request_id = "q1" })).Success);
    }

    [Fact]
    public async Task Permission_needs_the_pilot_level()
    {
        _host.Add("Chariot", SessionState.WaitingForInput, new PendingRequest("p1", PendingKind.Permission, "Bash rm", "rm -rf build"));
        Assert.False((await CallAsync("answer_permission", new { session = "Chariot", request_id = "p1", decision = "allow" })).Success);
        Assert.False((await CallAsync("send_message", new { session = "Chariot", text = "oui" })).Success);
        Assert.Empty(_host.Permissions);
    }

    [Fact]
    public async Task Permission_is_answered_after_reading_and_confirmation()
    {
        _level = SupervisorActionLevel.Pilot;
        _host.Add("Chariot", SessionState.WaitingForInput, new PendingRequest("p1", PendingKind.Permission, "Bash rm", "rm -rf build"));
        var allow = new { session = "Chariot", request_id = "p1", decision = "allow" };
        Assert.Contains("rm -rf build", (await CallAsync("answer_permission", allow)).Text);
        // Rappel aussitôt, puis phrase de l'utilisateur dite avant la relecture : ni l'un ni l'autre ne confirme.
        await CallAsync("answer_permission", allow);
        _tools.OnSaid(byUser: true);
        await CallAsync("answer_permission", allow);
        Assert.Empty(_host.Permissions);
        _tools.OnSaid(byUser: false);
        _tools.OnSaid(byUser: true);
        // La décision inverse demande sa propre confirmation.
        await CallAsync("answer_permission", new { session = "Chariot", request_id = "p1", decision = "deny" });
        Assert.Empty(_host.Permissions);
        await CallAsync("answer_permission", allow);
        _tools.OnSaid(byUser: false);
        _tools.OnSaid(byUser: true);
        await CallAsync("answer_permission", allow);
        Assert.Equal(["Chariot/p1: True"], _host.Permissions);
    }

    [Fact]
    public async Task Changed_permission_is_not_answered()
    {
        _level = SupervisorActionLevel.Pilot;
        _host.Add("Chariot", SessionState.WaitingForInput, new PendingRequest("p1", PendingKind.Permission, "Bash ls", "ls"));
        var allow = new { session = "Chariot", request_id = "p1", decision = "allow" };
        await CallAsync("answer_permission", allow);
        _tools.OnSaid(byUser: false);
        _tools.OnSaid(byUser: true);
        _host.Change("Chariot", session => session with { Pending = new PendingRequest("p2", PendingKind.Permission, "Bash rm", "rm") });
        Assert.False((await CallAsync("answer_permission", allow)).Success);
        Assert.Empty(_host.Permissions);
    }

    [Fact]
    public async Task Session_opens_in_a_known_project_only()
    {
        Assert.False((await CallAsync("open_session", new { project = "Inconnu", title = "T", prompt = "P" })).Success);
        Assert.False((await CallAsync("open_session", new { project = "NEMA", title = "T", prompt = "P", model = "inconnu" })).Success);
        Assert.True((await CallAsync("open_session", new { project = "nema", title = "T", prompt = "P" })).Success);
        Assert.Equal([@"C:\NEMA|T|P|"], _host.Opened);
    }

    [Fact]
    public async Task Unconditional_next_step_is_sent_at_the_end_of_the_turn()
    {
        Seen(_host.Add("Export", SessionState.Running));
        _host.Add("Chariot", SessionState.Idle);
        await CallAsync("watch_session", new { session = "Export", then_session = "Chariot", then_text = "Relis" });
        Seen(_host.Change("Export", session => session with { State = SessionState.Finished }));
        Assert.Equal(["Chariot: Relis"], _host.Sent);
        Assert.Single(_notices);
        Assert.Empty(_memory.Watches);
    }

    [Theory]
    [InlineData(true, SupervisorActionLevel.Transmit, SessionState.Finished)]
    [InlineData(false, SupervisorActionLevel.Inform, SessionState.Finished)]
    [InlineData(false, SupervisorActionLevel.Transmit, SessionState.Ended)]
    public async Task Next_step_waits_for_an_agreement(bool onlyIfSuccessful, SupervisorActionLevel level, SessionState end)
    {
        Seen(_host.Add("Export", SessionState.Running));
        _host.Add("Chariot", SessionState.Idle);
        await CallAsync("watch_session", new { session = "Export", then_session = "Chariot", then_text = "Relis", only_if_successful = onlyIfSuccessful });
        _level = level;
        Seen(_host.Change("Export", session => session with { State = end }));
        Assert.Empty(_host.Sent);
        Assert.Contains("Relis", Assert.Single(_notices));
    }

    [Fact]
    public async Task First_known_state_triggers_nothing_and_silence_keeps_the_events()
    {
        Seen(_host.Add("Déjà finie", SessionState.Finished));
        Assert.Empty(_memory.Journal);
        Seen(_host.Add("Export", SessionState.Running));
        await CallAsync("watch_session", new { session = "Export" });
        await CallAsync("set_silence", new { silent = true });
        _clock.Advance(TimeSpan.FromMinutes(5));
        Seen(_host.Change("Export", session => session with { State = SessionState.WaitingForInput, Pending = new("q1", PendingKind.Question, "On publie ?", "") }));
        Seen(_host.Change("Export", session => session with { State = SessionState.Running, Pending = null }));
        Seen(_host.Change("Export", session => session with { State = SessionState.Finished }));
        Assert.Empty(_notices);
        _clock.Advance(TimeSpan.FromMinutes(5));
        var report = (await CallAsync("whats_new")).Text;
        Assert.Contains("On publie ?", report);
        Assert.Contains("(handled since)", report);
        Assert.DoesNotContain("Déjà finie", report);
        Assert.StartsWith("Nothing new", (await CallAsync("whats_new")).Text);
    }

    [Fact]
    public void Repeated_error_and_conflict_are_signalled_once()
    {
        var first = _host.Add("Export", SessionState.Running);
        var second = _host.Add("Chariot", SessionState.Running);
        SupervisedStep Failed(int index) => new($"e{index}", Now, "Bash", "build", null, "erreur CS1002");
        _watcher.Inspect(first, [Failed(1), Failed(2)]);
        Assert.Empty(_notices);
        _watcher.Inspect(first, [Failed(1), Failed(2), Failed(3)]);
        _watcher.Inspect(first, [Failed(2), Failed(3), Failed(4)]);
        Assert.Single(_notices);
        _watcher.Inspect(first, [new("w1", Now, "Edit", "a.cs", @"C:\P\a.cs", null)]);
        _watcher.Inspect(second, [new("w2", Now.AddMinutes(1), "Edit", "a.cs", @"C:\p\A.cs", null)]);
        _watcher.Inspect(second, [new("w2", Now.AddMinutes(1), "Edit", "a.cs", @"C:\p\A.cs", null)]);
        Assert.Equal(2, _notices.Count);
        Assert.Contains("Export", _notices[1]);
        Assert.Contains("Chariot", _notices[1]);
    }

    [Fact]
    public void On_request_level_keeps_the_signals_for_the_report()
    {
        _interrupt = SupervisorInterruptLevel.OnRequest;
        SupervisedStep Failed(int index) => new($"e{index}", Now, "Bash", "build", null, "erreur");
        _watcher.Inspect(_host.Add("Export", SessionState.Running), [Failed(1), Failed(2), Failed(3)]);
        Assert.Empty(_notices);
        Assert.Single(_memory.Journal);
    }

    [Fact]
    public void Memory_survives_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var memory = new SupervisorMemory(path);
            memory.Add(new SupervisorEntry(Now, SupervisorEntryKind.User, "Bonjour"));
            memory.Add(new SupervisorWatch("w1", Guid.NewGuid(), "Export", Now));
            memory.IsSilent = true;
            var read = new SupervisorMemory(path);
            Assert.Equal("Bonjour", Assert.Single(read.Journal).Text);
            Assert.Equal("w1", Assert.Single(read.Watches).Id);
            Assert.True(read.IsSilent);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Conversation_opens_speaks_and_closes_after_a_silence()
    {
        var (supervisor, voice, spoken) = Create();
        var cues = new List<DictationCue>();
        supervisor.Cue += cues.Add;
        Assert.False(supervisor.IsAvailable);
        supervisor.OnPlan(Plan(20));
        await supervisor.StartAsync();
        Assert.Equal(ConversationState.Listening, supervisor.State);
        Assert.Equal("petit", voice.Start!.Model);
        supervisor.Announce("Export a fini.");
        Assert.Equal(["Export a fini."], voice.Texts);
        voice.Speak(byUser: true);
        supervisor.Announce("Chariot attend.");
        voice.Say(byUser: true, "Où en est Chariot ?");
        Assert.Single(voice.Texts);
        voice.Say(byUser: false, "Il attend.");
        Assert.Equal(2, voice.Texts.Count);
        Assert.Contains(_memory.Journal, entry => entry is { Kind: SupervisorEntryKind.User, Text: "Où en est Chariot ?" });
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(supervisor.IsActive);
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(supervisor.IsActive);
        Assert.True(voice.IsDisposed);
        Assert.Equal([DictationCue.Started, DictationCue.Stopped], cues);
        supervisor.Announce("Export a fini.");
        Assert.Equal(["Export a fini."], spoken);
    }

    [Fact]
    public async Task Limit_closes_the_conversation_and_is_told_once()
    {
        var (supervisor, voice, spoken) = Create();
        supervisor.OnPlan(Plan(20));
        await supervisor.StartAsync();
        supervisor.OnPlan(Plan(100));
        Assert.False(supervisor.IsActive);
        Assert.False(supervisor.IsAvailable);
        Assert.True(voice.IsDisposed);
        supervisor.OnPlan(Plan(100));
        Assert.Single(spoken);
        Assert.NotNull(supervisor.Message);
        _clock.Advance(TimeSpan.FromHours(3));
        Assert.Null(supervisor.Message);
        Assert.True(supervisor.IsAvailable);
        supervisor.OnPlan(null);
        Assert.False(supervisor.IsAvailable);
    }

    [Fact]
    public async Task Failed_opening_is_shown()
    {
        var (supervisor, voice, _) = Create();
        voice.Refusal = "micro refusé";
        supervisor.OnPlan(Plan(20));
        await supervisor.StartAsync();
        Assert.False(supervisor.IsActive);
        Assert.Contains("micro refusé", supervisor.Message);
        Assert.True(voice.IsDisposed);
    }

    [Fact]
    public async Task Closed_conversation_does_nothing_more()
    {
        _host.Add("Chariot", SessionState.Idle);
        var (supervisor, voice, _) = Create();
        supervisor.OnPlan(Plan(20));
        await supervisor.StartAsync();
        await supervisor.StopAsync();
        var answer = await voice.Execute!(new SupervisorCall("x", "send_message", JsonSerializer.SerializeToElement(new { session = "Chariot", text = "Continue" })));
        Assert.False(answer.Success);
        Assert.Empty(_host.Sent);
    }

    [Fact]
    public async Task Voice_is_handed_to_a_session_and_comes_back()
    {
        var session = _host.Add("Chariot", SessionState.Idle, voice: true);
        var (supervisor, voice, _) = Create();
        supervisor.OnPlan(Plan(20));
        await supervisor.StartAsync();
        await voice.Execute!(new SupervisorCall("x", "hand_over", JsonSerializer.SerializeToElement(new { session = "Chariot" })));
        Assert.False(supervisor.IsActive);
        Assert.Equal([session.Id], _host.Talks);
        supervisor.OnSessionHeard("Corrige le superviseur vocal");
        Assert.False(supervisor.IsActive);
        supervisor.OnSessionHeard("Reviens au superviseur.");
        Assert.True(supervisor.IsActive);
    }

    private (Supervisor Supervisor, FakeVoice Voice, List<string> Spoken) Create()
    {
        var voice = new FakeVoice();
        var spoken = new List<string>();
        var supervisor = new Supervisor(_host, _memory,
            () => new SupervisorSettings(true, _level, _interrupt, "petit", "", TimeSpan.FromMinutes(2)), _clock, action => action())
        {
            CreateVoice = () => voice,
            Speak = spoken.Add,
        };
        return (supervisor, voice, spoken);
    }

    private static CodexPlanUsage Plan(double used) => new(new CodexGauge(used, Now.AddHours(2)), new CodexGauge(10, Now.AddDays(3)), null);

    private void Seen(SupervisedSession session) => _watcher.Update(session);

    internal sealed class FakeVoice : ISupervisorVoice
    {
        public SupervisorStart? Start { get; private set; }

        public List<string> Texts { get; } = [];

        public string? Refusal { get; set; }

        public bool IsDisposed { get; private set; }

        public event Action<bool>? Speaking;

        public event Action<bool, string>? Said;

        public event Action<string?>? Ended { add { } remove { } }

        public event Action? LimitReached { add { } remove { } }

        public event Action<CodexPlanUsage>? PlanUsageChanged { add { } remove { } }

        public Func<SupervisorCall, Task<SupervisorAnswer>>? Execute { get; set; }

        public Task StartAsync(SupervisorStart start)
        {
            Start = start;
            return Refusal is null ? Task.CompletedTask : Task.FromException(new IOException(Refusal));
        }

        public Task SayAsync(string text)
        {
            Texts.Add(text);
            return Task.CompletedTask;
        }

        public void PlaySound(bool on)
        {
        }

        public Task StopAsync() => Task.CompletedTask;

        public void Speak(bool byUser) => Speaking?.Invoke(byUser);

        public void Say(bool byUser, string text) => Said?.Invoke(byUser, text);

        public void Dispose() => IsDisposed = true;
    }

    internal sealed class FakeHost : ISupervisorHost
    {
        private readonly List<SupervisedSession> _sessions = [];

        public List<string> Sent { get; } = [];

        public List<string> Replies { get; } = [];

        public List<string> Prepared { get; } = [];

        public List<string> Opened { get; } = [];

        public List<string> Permissions { get; } = [];

        public List<Guid> Talks { get; } = [];

        public bool CanPrepare { get; set; } = true;

        public SupervisedSession Add(string name, SessionState state, PendingRequest? pending = null, string project = "NEMA", bool archived = false, bool voice = false)
        {
            var session = new SupervisedSession(Guid.NewGuid(), name, project, "Claude", state, Pending: pending, IsArchived: archived, HasVoice: voice);
            _sessions.Add(session);
            return session;
        }

        public SupervisedSession Change(string name, Func<SupervisedSession, SupervisedSession> change)
        {
            var index = _sessions.FindIndex(session => session.Name == name);
            return _sessions[index] = change(_sessions[index]);
        }

        private string Name(Guid id) => _sessions.First(session => session.Id == id).Name;

        public IReadOnlyList<SupervisedSession> Sessions() => [.. _sessions];

        public IReadOnlyList<SupervisedProject> Projects() => [new("NEMA", @"C:\NEMA")];

        public Task<IReadOnlyList<TranscriptEntry>> ReadAsync(Guid session) => Task.FromResult<IReadOnlyList<TranscriptEntry>>([]);

        public Task<IReadOnlyList<SupervisorHit>> SearchAsync(string text) => Task.FromResult<IReadOnlyList<SupervisorHit>>([]);

        public Task<string> UsageAsync() => Task.FromResult("");

        public bool Send(Guid session, string text)
        {
            Sent.Add($"{Name(session)}: {text}");
            return true;
        }

        public bool Reply(Guid session, string requestId, string text)
        {
            Replies.Add($"{Name(session)}/{requestId}: {text}");
            return true;
        }

        public bool Prepare(Guid session, string text)
        {
            if (CanPrepare)
                Prepared.Add($"{Name(session)}: {text}");
            return CanPrepare;
        }

        public Guid Open(string folder, string title, string prompt, string model)
        {
            Opened.Add($"{folder}|{title}|{prompt}|{model}");
            return Guid.NewGuid();
        }

        public bool AnswerPermission(Guid session, string requestId, bool allow)
        {
            Permissions.Add($"{Name(session)}/{requestId}: {allow}");
            return true;
        }

        public void Talk(Guid session) => Talks.Add(session);
    }
}
