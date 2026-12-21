using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

[Collection("ChatDisplay")]
public class ChatViewModelTests
{
    // Le message de reprise est un singleton que SettingsTests réécrit (Apply) : état connu au début de chaque test.
    public ChatViewModelTests() => ChatDisplay.Instance.ResumeMessage = ChatViewModel.ResumePrompt;

    private static readonly HookSnapshot Idle = new(SessionState.WaitingForInput, null, false);
    private static readonly HookSnapshot Asking = new(SessionState.Running, null, PermissionPending: true);

    private static (ChatViewModel Chat, RecordingConsole Console, RecordingResponder Responder) Create()
    {
        var console = new RecordingConsole();
        var responder = new RecordingResponder();
        return (new ChatViewModel(console, responder), console, responder);
    }

    private static IReadOnlyList<TranscriptEntry> Entries(params string[] lines) =>
        lines.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList();

    private static RelayPermission Request(string id, bool suggestions = true) =>
        RelayPermission.FromHookInput(RelayInputs.Permission(suggestions: suggestions), id, DateTimeOffset.UtcNow, 1)!;

    [Fact]
    public void Jsonl_lines_become_chat_items()
    {
        var (chat, _, _) = Create();

        chat.Apply(Entries(
            Prompt("Liste les fichiers", 1),
            Assistant("tool_use", 100, 2, blocks: [TextBlock("Je **regarde**."), ToolUse("t1", "Bash", new { command = "ls", description = "Liste" })]),
            Prompt("sous-agent", 3, sidechain: true)), restarted: true);
        chat.Apply(Entries(ToolResult("t1", seconds: 4, isError: true, text: "introuvable")), restarted: false);

        // L'appel d'outil n'est dans le fil qu'en étape, son détail dans l'onglet Commandes.
        Assert.Collection(chat.Items,
            item => Assert.Equal("Liste les fichiers", Assert.IsType<ChatPromptItem>(item).Text),
            item => Assert.Equal("Je **regarde**.", Assert.IsType<ChatReplyItem>(item).Markdown),
            item => Assert.Equal("Liste", Assert.IsType<ChatStepItem>(Assert.Single(Assert.IsType<ChatStepsItem>(item).Entries)).Text));
        var tool = Assert.Single(chat.Commands);
        Assert.Equal(("Bash", "ls", "introuvable", true), (tool.Tool, tool.Summary, tool.Result, tool.IsError));
        Assert.False(tool.IsExpanded);
        tool.ToggleCommand.Execute(null);
        Assert.True(tool.IsExpanded);

        chat.Apply(Entries(Prompt("Recommence", 5)), restarted: true);
        Assert.IsType<ChatPromptItem>(Assert.Single(chat.Items));
        Assert.Empty(chat.Commands);
    }

    [Fact]
    public void Claude_code_lines_become_notices()
    {
        var (chat, _, _) = Create();

        chat.Apply([new TranscriptEntry(TranscriptEntryKind.Notice, DateTimeOffset.UtcNow, TranscriptEntries.InterruptedNotice, "")], false);

        var notice = Assert.IsType<ChatNoticeItem>(Assert.Single(chat.Items));
        Assert.Equal("Interrupted by the user", notice.Label);
        Assert.False(notice.HasDetail);
    }

    [Fact]
    public void Successive_reloads_show_a_single_line()
    {
        var (chat, _, _) = Create();
        var reloaded = new TranscriptEntry(TranscriptEntryKind.Notice, DateTimeOffset.UtcNow, TranscriptEntries.ReloadedNotice, "");

        chat.Apply([reloaded, reloaded], false);
        chat.Apply([reloaded], false);

        Assert.Equal(ChatNoticeItem.ReloadedLabel, Assert.IsType<ChatNoticeItem>(Assert.Single(chat.Items)).Label);
    }

    [Fact]
    public void Draft_is_sent_and_submitted()
    {
        var (chat, console, _) = Create();

        chat.Draft = "  ";
        chat.SendCommand.Execute(null);
        Assert.Empty(console.Sent);

        chat.Draft = "ligne 1\nligne 2\n";
        chat.SendCommand.Execute(null);
        chat.InterruptCommand.Execute(null);

        Assert.Equal([("ligne 1\nligne 2", true), (ChatViewModel.Escape, false)], console.Sent);
        Assert.Equal("", chat.Draft);
        Assert.False(chat.IsTerminalShown);
    }

    [Fact]
    public void StopButtonRequestsSessionStopWithoutSendingKeys()
    {
        var (chat, console, _) = Create();
        var requests = 0;
        chat.StopRequested += (_, _) => requests++;

        chat.StopCommand.Execute(null);

        Assert.Equal(1, requests);
        Assert.Empty(console.Sent);
    }

    [Fact]
    public void Ended_chat_relaunches_with_the_draft()
    {
        var (chat, console, _) = Create();
        chat.ApplyRelay(Asking, [Request("p1")]);
        var relaunched = new List<string>();
        var accepted = false;

        chat.End(text =>
        {
            relaunched.Add(text);
            return accepted;
        });
        Assert.True(chat.IsEnded);
        Assert.Empty(chat.Permissions);

        // Relance refusée : le message reste dans la saisie.
        chat.Draft = "Bonjour";
        chat.SendCommand.Execute(null);
        Assert.Equal("Bonjour", chat.Draft);

        accepted = true;
        chat.SendCommand.Execute(null);
        Assert.Equal(["Bonjour", "Bonjour"], relaunched);
        Assert.Equal("", chat.Draft);
        Assert.Empty(console.Sent);
    }

    [Fact]
    public void Ended_chat_draft_is_cleared_before_the_relaunch_switches_the_view()
    {
        var (chat, console, _) = Create();
        string? draftDuringRelaunch = null;
        chat.End(text =>
        {
            draftDuringRelaunch = chat.Draft;
            return true;
        });
        chat.Draft = "Bonjour";

        chat.SendCommand.Execute(null);

        // Pendant la relance, la saisie est déjà vidée : le message parti n'est pas gardé comme brouillon
        // par le basculement d'affichage, qui le remettrait dans la saisie au retour de la session.
        Assert.Equal("", draftDuringRelaunch);
        Assert.Equal("", chat.Draft);
        Assert.Empty(console.Sent);
    }

    [Fact]
    public void Pause_is_requested_while_running_and_resume_sends_continue()
    {
        var (chat, console, responder) = Create();
        var running = new HookSnapshot(SessionState.Running, null, false);
        chat.ApplyRelay(running, []);

        // Pendant le travail : pause demandée, puis annulée d'un second clic, puis redemandée.
        chat.PauseCommand.Execute(null);
        Assert.True(chat.IsPauseRequested);
        chat.PauseCommand.Execute(null);
        Assert.False(chat.IsPauseRequested);
        chat.PauseCommand.Execute(null);
        chat.ApplyRelay(running, []);
        Assert.True(chat.IsPauseRequested);

        // Claude s'arrête : le bouton passe à Reprendre, la pause reste posée pour les sous-agents en arrière-plan.
        chat.ApplyRelay(Idle, []);
        Assert.False(chat.IsPauseRequested);
        Assert.Equal([true, false, true], responder.Pauses);
        // Saisie vide : "continue", qui retire la pause.
        chat.PauseCommand.Execute(null);
        Assert.Equal([("continue", true)], console.Sent);
        Assert.False(responder.Pauses[^1]);

        // Un message envoyé pendant la pause l'annule. Saisie remplie : Reprendre la laisse, envoie seulement "continue".
        chat.ApplyRelay(running, []);
        chat.PauseCommand.Execute(null);
        chat.Draft = "Reprends sans toucher aux tests";
        chat.SendCommand.Execute(null);
        Assert.False(chat.IsPauseRequested);
        chat.ApplyRelay(Idle, []);
        chat.Draft = "Fais la doc";
        chat.PauseCommand.Execute(null);
        Assert.Equal(("continue", true), console.Sent[^1]);
        Assert.Equal("Fais la doc", chat.Draft);

        // Session arrêtée : la pause est retirée et Reprendre relance la session avec "continue", saisie gardée.
        chat.ApplyRelay(running, []);
        chat.PauseCommand.Execute(null);
        var relaunched = new List<string>();
        chat.End(text =>
        {
            relaunched.Add(text);
            return true;
        });
        Assert.False(chat.IsPauseRequested);
        chat.PauseCommand.Execute(null);
        Assert.Equal(["continue"], relaunched);
        Assert.Equal("Fais la doc", chat.Draft);
    }

    [Fact]
    public void Resume_without_message_only_lifts_the_pause_or_restarts_the_session()
    {
        var (chat, console, responder) = Create();
        ChatDisplay.Instance.ResumeMessage = "";
        try
        {
            chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, false), []);
            chat.PauseCommand.Execute(null);
            chat.ApplyRelay(Idle, []);
            chat.PauseCommand.Execute(null);
            Assert.Empty(console.Sent);
            Assert.False(responder.Pauses[^1]);

            var relaunched = new List<string>();
            chat.End(text =>
            {
                relaunched.Add(text);
                return true;
            });
            chat.PauseCommand.Execute(null);
            Assert.Equal([""], relaunched);
        }
        finally
        {
            ChatDisplay.Instance.ResumeMessage = ChatViewModel.ResumePrompt;
        }
    }

    [Fact]
    public void Message_sent_during_startup_waits_until_ready()
    {
        var (chat, console, _) = Create();
        chat.Starting(null);
        Assert.False(chat.IsStarting);

        // Le premier message attend Claude Code, la suite reste dans la saisie.
        chat.Draft = "Bonjour";
        chat.SendCommand.Execute(null);
        chat.Draft = "Suite";
        chat.SendCommand.Execute(null);
        Assert.True(chat.IsStarting);
        Assert.Equal("Suite", chat.Draft);
        Assert.Empty(console.Sent);
        Assert.Equal([("Bonjour", ChatViewModel.WaitingStatus)], Pending(chat));

        chat.Ready();
        Assert.False(chat.IsStarting);
        Assert.Equal([("Bonjour", true)], console.Sent);
        Assert.Equal([("Bonjour", ChatViewModel.SendingStatus)], Pending(chat));
        chat.SendCommand.Execute(null);
        Assert.Equal([("Bonjour", true), ("Suite", true)], console.Sent);

        // Arrêt avant d'être prêt : le message en attente revient dans la saisie, sa bulle part, comme celles des
        // messages envoyés que Claude Code n'a pas écrits.
        chat.Starting("Relance");
        Assert.Equal(ChatViewModel.WaitingStatus, Pending(chat)[^1].Status);
        chat.End(_ => true);
        Assert.False(chat.IsStarting);
        Assert.Equal("Relance", chat.Draft);
        Assert.Empty(chat.Items);

        // Ni le texte de reprise d'un compactage ni une commande n'ont de bulle : Claude Code ne les écrit pas comme un message.
        var (resumed, _, _) = Create();
        resumed.Starting(BackgroundCompaction.ResumeIntroduction + "\n\nRésumé");
        resumed.Ready();
        resumed.Draft = "/compact";
        resumed.SendCommand.Execute(null);
        Assert.Empty(resumed.Items);
    }

    /// <summary>Bulles provisoires du fil : texte et état d'envoi.</summary>
    private static List<(string Text, string? Status)> Pending(ChatViewModel chat) =>
        chat.Items.OfType<ChatPromptItem>().Where(item => item.IsPending).Select(item => (item.Text, item.Status)).ToList();

    /// <summary>
    /// Horloge des tests, réglée sur les heures des lignes synthétiques ; elle n'avance qu'à la demande
    /// (<see cref="Advance"/>), qui déclenche les minuteries échues, une fois par avance ; une minuterie périodique
    /// repart pour une période.
    /// </summary>
    internal sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private readonly List<TestTimer> _timers = [];

        public override DateTimeOffset GetUtcNow() => now;

        /// <summary>Minuteries en cours.</summary>
        public int TimerCount => _timers.Count;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new TestTimer(() => callback(state), now + dueTime, period, _timers);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delay)
        {
            now += delay;
            foreach (var timer in _timers.Where(timer => timer.Due <= now).ToList())
            {
                if (timer.Period == Timeout.InfiniteTimeSpan)
                    timer.Dispose();
                else
                    timer.Due = now + timer.Period;
                timer.Fire();
            }
        }

        private sealed class TestTimer(Action fire, DateTimeOffset due, TimeSpan period, List<TestTimer> timers) : ITimer
        {
            public DateTimeOffset Due { get; set; } = due;

            public TimeSpan Period => period;

            public void Fire() => fire();

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose() => timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public void Working_line_counts_the_time_and_tokens_until_the_turn_ends()
    {
        var clock = new TestClock(Start);
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: clock);
        var text = Localizer.Instance;
        var task = new TranscriptTask("1", "Tests", "Lancement des tests", TranscriptTaskStatus.InProgress);
        SubagentInfo Subagent(string id, int seconds) => new(id, null, "Revue", Start.AddSeconds(seconds), null, SubagentState.Running);
        var transcript = new TranscriptSnapshot(SessionState.Running, null, null, 200_000, [Subagent("a1", 1), Subagent("a2", 2), Subagent("a0", -5)], [task])
        {
            TurnOutputTokens = 1234,
        };
        var running = new SessionActivity(new HookSnapshot(SessionState.Running, Start, false), transcript) { StartedAt = Start };

        // Temps compté par HAICtor, jetons du .jsonl, sous-agents de ce lancement, tâche en cours de la liste.
        chat.ApplyActivity(running);
        Assert.Equal((true, text["The agent is working…"], "0s · " + text.Format("{0} tokens", "↓ 1.2k") + " · " + text.Format("{0} tasks running", 2), "Lancement des tests"),
            (chat.Work.IsWorking, chat.Work.Message, chat.Work.Details, chat.Work.TaskText));
        Assert.Equal(1, clock.TimerCount);
        clock.Advance(TimeSpan.FromSeconds(65));
        Assert.StartsWith("1m 5s · ", chat.Work.Details);
        chat.InterruptCommand.Execute(null);
        Assert.Equal([(ChatViewModel.Escape, false)], console.Sent);

        // Choix à l'écran, puis fin du tour : la ligne disparaît et la minuterie s'arrête.
        chat.ApplyActivity(running with { Screen = new TerminalScreen(Menu: true) });
        Assert.False(chat.Work.IsWorking);
        Assert.Equal(0, clock.TimerCount);
        chat.ApplyActivity(running with { Hooks = new HookSnapshot(SessionState.Finished, Start.AddSeconds(70), false), Transcript = null });
        Assert.Equal((false, null, null), (chat.Work.IsWorking, chat.Work.Message, chat.Work.Details));
    }

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(65, "1m 5s")]
    [InlineData(3723, "1h 2m 3s")]
    public void Elapsed_time_is_written_like_Claude_Code(int seconds, string expected) =>
        Assert.Equal(expected, ChatWorkLine.FormatElapsed(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Message_that_claude_code_did_not_write_can_be_sent_again_or_removed()
    {
        var clock = new TestClock(Start);
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: clock);
        chat.Draft = "Bonjour";
        chat.SendCommand.Execute(null);
        clock.Advance(ChatViewModel.ReceiptDelay - TimeSpan.FromSeconds(1));
        var bubble = Assert.IsType<ChatPromptItem>(Assert.Single(chat.Items));
        Assert.Equal((ChatViewModel.SendingStatus, null, false), (bubble.Status, bubble.Action, bubble.CanRemove));

        // Rien d'écrit dans le délai : la bulle le dit et propose de renvoyer le message ou de le retirer.
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((ChatViewModel.NotSentStatus, ChatViewModel.SendAgainAction, true), (bubble.Status, bubble.Action, bubble.CanRemove));
        bubble.ActionCommand!.Execute(null);
        Assert.Equal([("Bonjour", true), ("Bonjour", true)], console.Sent);
        Assert.Equal((ChatViewModel.SendingStatus, null, false), (bubble.Status, bubble.Action, bubble.CanRemove));
        // Le premier envoi resté dans la saisie de Claude Code part avec le second : la bulle est confirmée.
        chat.Apply(Entries(Prompt("Bonjour\nBonjour", 16)), restarted: false);
        Assert.Empty(Pending(chat));

        chat.Draft = "Perdu";
        chat.SendCommand.Execute(null);
        clock.Advance(ChatViewModel.ReceiptDelay);
        Assert.Equal([("Perdu", ChatViewModel.NotSentStatus)], Pending(chat));
        chat.Items.OfType<ChatPromptItem>().Last().RemoveCommand!.Execute(null);
        Assert.Empty(Pending(chat));
        Assert.Equal(3, console.Sent.Count);
    }

    [Fact]
    public void Queued_message_is_sent_now_by_interrupting_claude()
    {
        var clock = new TestClock(Start);
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: clock);
        chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, false), []);
        chat.Draft = "Continue";
        chat.SendCommand.Execute(null);
        var bubble = Assert.IsType<ChatPromptItem>(Assert.Single(chat.Items));

        // Ni la sortie d'un message absorbé, ni celle de la file qui se vide n'ont d'effet ; une ligne de sous-agent non plus.
        chat.Apply(Entries(
            QueueOperation("remove", "Continue", 0, "absorbed_mid_turn"),
            QueueOperation("dequeue", null, 0)), restarted: false);
        Assert.Equal((ChatViewModel.QueuedStatus, null), (bubble.Status, bubble.Action));
        Assert.Empty(TranscriptEntries.Parse(QueueOperation("enqueue", "Continue", 0)));

        // Dans la file de Claude Code : Envoyer maintenant interrompt Claude (Échap), sans retaper le message.
        chat.Apply(Entries(QueueOperation("enqueue", "Continue", 0)), restarted: false);
        Assert.Equal((ChatViewModel.QueuedStatus, ChatViewModel.SendNowAction, true), (bubble.Status, bubble.Action, bubble.CanRemove));
        bubble.ActionCommand!.Execute(null);
        Assert.Equal([("Continue", true), (ChatViewModel.Escape, false)], console.Sent);
        Assert.Equal((ChatViewModel.SendingStatus, null), (bubble.Status, bubble.Action));

        // Toujours en file après le délai : le bouton revient.
        clock.Advance(ChatViewModel.ReceiptDelay);
        Assert.Equal((ChatViewModel.QueuedStatus, ChatViewModel.SendNowAction), (bubble.Status, bubble.Action));

        // Remis dans la saisie de l'agent (Échap sans tour en cours) : il n'y a plus qu'à retirer la bulle.
        chat.Apply(Entries(QueueOperation("popAll", "Continue", 20)), restarted: false);
        Assert.Equal((ChatViewModel.ReturnedStatus, null, true), (bubble.Status, bubble.Action, bubble.CanRemove));

        // Repris dans la file puis abandonné à l'arrêt des agents de fond : il peut repartir.
        chat.Apply(Entries(QueueOperation("enqueue", "Continue", 21), QueueOperation("remove", "Continue", 22, "cleared_on_cancel")), restarted: false);
        Assert.Equal((ChatViewModel.NotSentStatus, ChatViewModel.SendAgainAction, true), (bubble.Status, bubble.Action, bubble.CanRemove));
    }

    [Fact]
    public void Queued_message_is_removed_from_claude_code_queue_and_the_others_sent_again()
    {
        var clock = new TestClock(Start);
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder(), clock: clock);
        chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, false), []);
        foreach (var message in new[] { "Un", "Deux", "Trois" })
        {
            chat.Draft = message;
            chat.SendCommand.Execute(null);
        }
        chat.Apply(Entries(QueueOperation("enqueue", "Un", 0), QueueOperation("enqueue", "Deux", 0), QueueOperation("enqueue", "Trois", 0)), restarted: false);
        console.Sent.Clear();

        // Croix de "Deux" : flèche haut (la file revient dans la saisie), Ctrl+L la vide, "Un" et "Trois" repartent.
        chat.Items.OfType<ChatPromptItem>().Single(item => item.Text == "Deux").RemoveCommand!.Execute(null);
        Assert.Equal([("Un", ChatViewModel.SendingStatus), ("Trois", ChatViewModel.SendingStatus)], Pending(chat));
        Assert.Equal([(TerminalKeys.Up, false)], console.Sent);
        clock.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal([(TerminalKeys.Up, false), (MessageRewind.ClearInput, false), ("Un", true), ("Trois", true)], console.Sent);

        // La file rendue à la saisie ne change pas les bulles, leur retour dans la file les y remet.
        chat.Apply(Entries(QueueOperation("popAll", "Un\nDeux\nTrois", 1), QueueOperation("enqueue", "Un", 1), QueueOperation("enqueue", "Trois", 1)), restarted: false);
        Assert.Equal([("Un", ChatViewModel.QueuedStatus), ("Trois", ChatViewModel.QueuedStatus)], Pending(chat));
    }

    [Fact]
    public void Queued_message_bubble_is_replaced_once_absorbed()
    {
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), clock: new TestClock(Start.AddSeconds(10)));
        string[] lines = [Prompt("Continue", 0), Assistant("end_turn", 100, 1, blocks: [TextBlock("Fait.")])];
        chat.Apply(Entries(lines), restarted: true);
        chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, false), []);

        // Message identique à un plus ancien, envoyé pendant que l'agent travaille.
        chat.Draft = "Continue";
        chat.SendCommand.Execute(null);
        Assert.Equal([("Continue", ChatViewModel.QueuedStatus)], Pending(chat));

        // La réponse en cours s'écrit avant la bulle, qui reste en fin de fil, même à la relecture complète.
        lines = [.. lines, Assistant("tool_use", 100, 11, blocks: [TextBlock("Je lis."), ToolUse("t1", "Read", new { file_path = "a" })])];
        chat.Apply(Entries(lines[^1]), restarted: false);
        chat.Apply(Entries(lines), restarted: true);
        Assert.Equal("Je lis.", Assert.IsType<ChatReplyItem>(chat.Items[^3]).Markdown);
        Assert.IsType<ChatStepsItem>(chat.Items[^2]);
        Assert.True(Assert.IsType<ChatPromptItem>(chat.Items[^1]).IsPending);

        // Absorbé par la réponse en cours : la bulle lue remplace la provisoire, sans doublon.
        lines = [.. lines, Queued("Continue", 12)];
        chat.Apply(Entries(lines[^1]), restarted: false);
        chat.Apply(Entries(lines), restarted: true);
        Assert.Empty(Pending(chat));
        Assert.Equal(["Continue", "Continue"], chat.Items.OfType<ChatPromptItem>().Select(item => item.Text));
    }

    [Fact]
    public void Pasted_message_with_attachments_has_a_single_bubble()
    {
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), clock: new TestClock(Start));
        chat.AddFiles([@"C:\Images\capture.png"]);
        chat.Draft = "Ligne 1\nLigne 2";
        chat.SendCommand.Execute(null);
        var bubble = Assert.IsType<ChatPromptItem>(Assert.Single(chat.Items));
        Assert.Equal(("Ligne 1\nLigne 2", ChatViewModel.SendingStatus), (bubble.Text, bubble.Status));
        Assert.Equal([@"C:\Images\capture.png"], bubble.Attachments.Select(attachment => attachment.Path));

        // Écrit en message ordinaire, texte collé encadré et sauts de ligne Windows.
        chat.Apply(Entries(Prompt("<pasted_content id=\"ab12\">\r\nLigne 1\r\nLigne 2\r\n</pasted_content id=\"ab12\">\r\n@\"C:\\Images\\capture.png\"", 1)), restarted: false);

        var read = Assert.IsType<ChatPromptItem>(Assert.Single(chat.Items));
        Assert.False(read.IsPending);
        Assert.DoesNotContain("pasted_content", read.Text);
        Assert.Single(read.Attachments);
    }

    [Theory]
    [InlineData("/model", true)]
    [InlineData("/MCP ", true)]
    [InlineData("/model opus", false)]
    [InlineData("/compact", false)]
    [InlineData("model", false)]
    public void Interactive_commands_are_recognized(string text, bool interactive) =>
        Assert.Equal(interactive, ChatViewModel.IsInteractiveCommand(text));

    /// <summary>
    /// Écran ouvert par une commande interactive : menu lisible, il reste en carte dans le chat ; écran illisible, le
    /// terminal s'affiche après le délai ; retour à la saisie, rien.
    /// </summary>
    [Theory]
    [InlineData("menu", false)]
    [InlineData("unreadable", true)]
    [InlineData("input", false)]
    public void Interactive_commands_show_the_terminal_only_for_unreadable_screens(string screen, bool terminal)
    {
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), clock: clock);
        chat.Draft = "/mcp";
        chat.SendCommand.Execute(null);
        Assert.False(chat.IsTerminalShown);

        chat.ApplyActivity(new SessionActivity
        {
            Screen = screen switch
            {
                "menu" => new TerminalScreen(Menu: true) { Choices = new TerminalMenu("", "serveur-a\nserveur-b", 0) },
                "unreadable" => new TerminalScreen(),
                _ => new TerminalScreen(InputBox: true),
            },
        });
        clock.Advance(ChatViewModel.InteractiveScreenDelay);

        Assert.Equal(terminal, chat.IsTerminalShown);
        Assert.Equal(0, clock.TimerCount);
    }

    [Fact]
    public void Permission_cards_are_answered_in_haictor()
    {
        var (chat, _, responder) = Create();
        var bash = Request("p1");

        chat.ApplyRelay(Asking, [bash]);

        var card = Assert.Single(chat.Permissions);
        Assert.Equal(("Bash", "ls", "command: ls"), (card.Tool, card.Summary, card.Parameters));
        Assert.True(card.CanAllowAlways);
        Assert.True(chat.IsRunning);
        Assert.False(chat.TerminalQuestion);

        card.AllowAlwaysCommand.Execute(null);
        Assert.Equal([("p1", PermissionChoice.AllowAlways)], responder.Calls);
        Assert.Empty(chat.Permissions);
        // L'outil tourne encore : les hooks gardent la demande en cours, sans question dans le terminal.
        chat.ApplyRelay(Asking, []);
        Assert.False(chat.TerminalQuestion);

        chat.ApplyRelay(Asking, [Request("p2", suggestions: false)]);
        Assert.False(chat.Permissions[0].CanAllowAlways);
        chat.Permissions[0].DenyCommand.Execute(null);
        Assert.Equal(("p2", PermissionChoice.Deny), responder.Calls[^1]);
    }

    [Fact]
    public void Answers_to_permission_requests_stay_in_the_chat()
    {
        using var folder = new TempDirectory();
        var log = new PermissionDecisionLog(folder.Path);
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), decisions: log);
        RelayPermission Read(string id, int seconds) => RelayPermission.FromHookInput(
            RelayInputs.Permission("Read", suggestions: false, input: """{"file_path":"a"}"""), id, Start.AddSeconds(seconds), 1)!;
        string[] lines =
        [
            // Même lecture, plus ancienne, autorisée sans demande : pas de bulle.
            Assistant("tool_use", 100, 0, blocks: [ToolUse("t0", "Read", new { file_path = "a" })]),
            ToolResult("t0", seconds: 1),
            Assistant("tool_use", 100, 199, blocks: [ToolUse("t1", "Read", new { file_path = "a" })]),
        ];
        chat.Apply(Entries(lines), restarted: true);

        // Appel d'outil déjà lu : la bulle arrive dès la réponse.
        chat.ApplyRelay(Asking, [Read("p1", 200)]);
        chat.Permissions[0].AllowCommand.Execute(null);
        var answer = Assert.Single(chat.Items.OfType<ChatAnswerItem>());
        var line = Assert.Single(answer.Lines);
        Assert.Equal((Localizer.Instance["Allowed"], "Read a"), (line.Header, line.Answer));

        // Réponse avant l'arrivée de l'appel d'outil : la bulle suit l'appel.
        chat.ApplyRelay(Asking, [Read("p2", 300)]);
        chat.Permissions[0].DenyCommand.Execute(null);
        Assert.Single(chat.Items.OfType<ChatAnswerItem>());
        lines = [.. lines, ToolResult("t1", seconds: 201), Assistant("tool_use", 100, 299, blocks: [ToolUse("t2", "Read", new { file_path = "a" })])];
        chat.Apply(Entries(lines[3..]), restarted: false);
        Assert.Equal(Localizer.Instance["Denied"], Assert.IsType<ChatAnswerItem>(chat.Items[^1]).Lines[0].Header);

        // Fil relu dans un autre chat (HAICtor rouvert) : mêmes bulles, aux mêmes appels.
        var reopened = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), decisions: log);
        reopened.Apply(Entries(lines), restarted: true);
        Assert.Equal([Localizer.Instance["Allowed"], Localizer.Instance["Denied"]],
            reopened.Items.OfType<ChatAnswerItem>().Select(item => item.Lines[0].Header));
        Assert.Equal([2, 3], reopened.Items.OfType<ChatAnswerItem>().Select(item => item.CommandsBefore));
    }

    [Fact]
    public void Requests_go_to_the_terminal_when_it_is_shown()
    {
        var (chat, _, responder) = Create();
        chat.ApplyRelay(Asking, [Request("p1")]);

        chat.Permissions[0].TerminalCommand.Execute(null);

        Assert.True(chat.IsTerminalShown);
        Assert.Empty(chat.Permissions);
        Assert.Equal([("p1", (PermissionChoice?)null)], responder.Calls);

        chat.ApplyRelay(Asking, [Request("p2")]);
        Assert.Empty(chat.Permissions);
        Assert.Equal(("p2", (PermissionChoice?)null), responder.Calls[^1]);
    }

    [Fact]
    public void Showing_the_terminal_releases_waiting_cards()
    {
        var (chat, _, responder) = Create();
        chat.ApplyRelay(Asking, [Request("p1"), Request("p2")]);

        chat.ToggleViewCommand.Execute(null);

        Assert.Empty(chat.Permissions);
        Assert.Equal(["p1", "p2"], responder.Calls.Select(call => call.Id));
    }

    [Fact]
    public void Questions_without_a_card_are_announced()
    {
        var (chat, _, _) = Create();
        // Relais puis activité, dans l'ordre du gestionnaire de sessions.
        void Relay(HookSnapshot hooks, TerminalScreen? screen = null, params RelayPermission[] permissions)
        {
            chat.ApplyRelay(hooks, permissions);
            chat.ApplyActivity(new SessionActivity(hooks) { Screen = screen });
        }

        Relay(Idle);
        Assert.False(chat.TerminalQuestion);

        Relay(Idle with { Question = true });
        Assert.True(chat.TerminalQuestion);

        Relay(Asking);
        Assert.True(chat.TerminalQuestion);

        Relay(Asking, permissions: Request("p1"));
        Assert.False(chat.TerminalQuestion);

        // Carte répondue, l'outil tourne encore : plus de bandeau, sauf si une autre demande attend dans le terminal.
        chat.Permissions[0].AllowCommand.Execute(null);
        Assert.False(chat.TerminalQuestion);
        Relay(Asking, new TerminalScreen(Menu: true));
        Assert.True(chat.TerminalQuestion);

        // Menu ouvert sans aucun hook (confiance du dossier, /model).
        Relay(Idle, new TerminalScreen(Menu: true));
        Assert.True(chat.TerminalQuestion);

        chat.ShowTerminalCommand.Execute(null);
        Relay(Asking);
        Assert.False(chat.TerminalQuestion);
    }

    [Fact]
    public void Cards_of_vanished_requests_are_removed()
    {
        var (chat, _, responder) = Create();
        chat.ApplyRelay(Asking, [Request("p1")]);

        chat.ApplyRelay(Idle, []);

        Assert.Empty(chat.Permissions);
        Assert.Empty(responder.Calls);
    }

    [Fact]
    public void Attachments_are_sent_as_quoted_mentions()
    {
        var (chat, console, _) = Create();

        chat.AddFiles([@"C:\Images\capture.png", @"C:\Docs\plan de masse.pdf", @"c:\images\CAPTURE.png"]);
        Assert.Equal([true, false], chat.Attachments.Select(attachment => attachment.IsImage));
        chat.Attachments[1].RemoveCommand!.Execute(null);
        chat.AddFiles([@"C:\Docs\note.txt"]);
        chat.Draft = "Regarde \n";
        chat.SendCommand.Execute(null);

        // Message fait des seules pièces jointes : envoyé lui aussi.
        chat.AddFiles([@"C:\Images\seule.jpg"]);
        chat.SendCommand.Execute(null);

        Assert.Equal(
        [
            ("Regarde\n@\"C:\\Images\\capture.png\"\n@\"C:\\Docs\\note.txt\" ", true),
            ("@\"C:\\Images\\seule.jpg\" ", true),
        ], console.Sent);
        Assert.Empty(chat.Attachments);
    }

    [Fact]
    public void Sent_message_shows_its_attachments_in_the_bubble()
    {
        using var folder = new TempDirectory();
        var image = Path.Combine(folder.Path, "capture.png");
        File.WriteAllBytes(image, [0]);
        var message = ChatMessage.Compose("Ligne 1\nLigne 2", [image, Path.Combine(folder.Path, "absente.png"), @"C:\Docs\plan.pdf"]);

        var bubble = new ChatPromptItem(DateTimeOffset.UtcNow, message.Replace("\n", "\r\n"));
        Assert.Equal("Ligne 1\r\nLigne 2", bubble.Text);
        Assert.Equal([(true, "capture.png"), (false, "absente.png"), (false, "plan.pdf")],
            bubble.Attachments.Select(attachment => (attachment.HasPreview, attachment.Name)));
        Assert.Null(bubble.Attachments[0].RemoveCommand);

        var only = new ChatPromptItem(DateTimeOffset.UtcNow, ChatMessage.Compose("", [image]));
        Assert.False(only.HasText);
        Assert.Equal("Mail à @\"Jean\" demain", new ChatPromptItem(DateTimeOffset.UtcNow, "Mail à @\"Jean\" demain").Text);
    }

    [Fact]
    public void Unsent_message_comes_back_with_its_attachments()
    {
        var (chat, _, _) = Create();
        chat.Starting(null);
        chat.Draft = "Bonjour";
        chat.AddFiles([@"C:\Images\capture.png"]);
        chat.SendCommand.Execute(null);
        Assert.Empty(chat.Attachments);

        chat.End(_ => false);
        Assert.Equal("Bonjour", chat.Draft);
        Assert.Equal([@"C:\Images\capture.png"], chat.Attachments.Select(attachment => attachment.Path));
    }

    [Fact]
    public void Old_pasted_images_are_cleaned_up()
    {
        using var directory = new TempDirectory();
        var folder = new PastedImageFolder(Path.Combine(directory.Path, "attachments"));
        folder.CleanUp(DateTime.Now);
        var now = new DateTime(2026, 11, 16, 14, 30, 0);
        var old = folder.NewFile(now);
        var recent = folder.NewFile(now);
        Assert.Matches(@"image_20261116_1430_[0-9a-f]{6}\.png$", old);
        File.WriteAllBytes(old, [0]);
        File.WriteAllBytes(recent, [0]);
        File.SetLastWriteTime(old, now - PastedImageFolder.MaxAge - TimeSpan.FromHours(1));
        File.SetLastWriteTime(recent, now);

        folder.CleanUp(now);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void LongMessageIsFoldedUntilExpanded()
    {
        var lines = Enumerable.Range(1, 25).Select(n => $"Ligne {n}").ToList();
        var bubble = new ChatPromptItem(DateTimeOffset.Now, string.Join("\r\n", lines));

        Assert.True(bubble.IsLong);
        Assert.Equal(string.Join("\r\n", lines.Take(20)) + "\n[...]", bubble.DisplayText);
        bubble.ToggleExpandCommand.Execute(null);
        Assert.Equal(bubble.Text, bubble.DisplayText);
        bubble.ToggleExpandCommand.Execute(null);
        Assert.EndsWith("[...]", bubble.DisplayText);

        var short20 = new ChatPromptItem(DateTimeOffset.Now, string.Join("\n", lines.Take(20)) + "\n");
        Assert.False(short20.IsLong);
        Assert.Equal(short20.Text, short20.DisplayText);
    }

    /// <summary>
    /// Conversations d'avant les compactages : la plus récente en tête du fil, sans retour en arrière, les plus
    /// anciennes une à une par la ligne d'affichage (une conversation disparue est sautée) ; une relecture complète
    /// de la conversation en cours les garde.
    /// </summary>
    [Fact]
    public async Task Earlier_conversations_stay_above_the_current_one()
    {
        var (chat, _, _) = Create();
        chat.Apply(Entries(Prompt("Maintenant", 9)), restarted: true);

        await chat.SetEarlierAsync([
            () => Entries(Prompt("Avant", 5, uuid: "u2"), Assistant("end_turn", 10, 6, blocks: [TextBlock("Réponse d'avant")])),
            () => [],
            () => Entries(Prompt("Bien avant", 1)),
        ]);
        Assert.IsType<ChatEarlierItem>(chat.Items[0]);
        Assert.Equal(["Avant", "Maintenant"], chat.Items.OfType<ChatPromptItem>().Select(p => p.Text));
        Assert.False(chat.Items.OfType<ChatPromptItem>().First().CanRewind);

        chat.Apply(Entries(Prompt("Maintenant", 9), Prompt("Ensuite", 10)), restarted: true);
        Assert.Equal(["Avant", "Maintenant", "Ensuite"], chat.Items.OfType<ChatPromptItem>().Select(p => p.Text));

        await chat.ShowEarlierAsync();
        Assert.IsNotType<ChatEarlierItem>(chat.Items[0]);
        Assert.Equal(["Bien avant", "Avant", "Maintenant", "Ensuite"], chat.Items.OfType<ChatPromptItem>().Select(p => p.Text));
    }
}
