using System.Globalization;
using System.Text.Json;
using HAICtor.Core.Activity;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

public class HookActivityTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);

    private static HookSnapshot Apply(params RelayEvent[] hooks)
    {
        var activity = new HookActivity();
        foreach (var hook in hooks)
            activity.Apply(hook);
        return activity.Snapshot();
    }

    private static RelayEvent Hook(string name, int seconds = 0, string? tool = null, string? type = null, string? source = null, string? agent = null) =>
        RelayEvent.FromHookInput(RelayInputs.Hook(name, tool, type, source, agent), Start.AddSeconds(seconds))!;

    [Fact]
    public void Pause_of_the_main_session_ends_the_turn()
    {
        var paused = Hook("PostToolUse", 2, "Bash") with { Event = RelayPause.Event };
        Assert.Equal(SessionState.Finished, Apply(Hook("UserPromptSubmit"), Hook("PostToolUse", 2, "Bash"), paused).State);
        // Sous-agent arrêté : la session principale continue jusqu'à son propre arrêt.
        Assert.Equal(SessionState.Running, Apply(Hook("UserPromptSubmit"), paused with { Agent = "a1" }).State);
    }

    [Fact]
    public void Tool_finishing_after_the_pause_does_not_restart_the_turn()
    {
        // Arrêt au PreToolUse : Claude Code exécute quand même l'outil, puis s'arrête sans hook Stop.
        var paused = Hook("PreToolUse", 2, "Bash") with { Event = RelayPause.Event };
        Assert.Equal(SessionState.Finished,
            Apply(Hook("UserPromptSubmit"), Hook("PreToolUse", 2, "Bash"), paused, Hook("PostToolUse", 3, "Bash")).State);
        // Suite relevée le 2026-11-19 : Read et Bash lancés dans la même réponse, arrêt au PreToolUse de Read, pause
        // retirée par HAICtor à la fin du tour, puis le Bash passe sans nouvel arrêt et sans hook Stop.
        var pausedRead = Hook("PreToolUse", 2, "Read") with { Event = RelayPause.Event };
        Assert.Equal(SessionState.Finished,
            Apply(Hook("UserPromptSubmit"), Hook("PreToolUse", 2, "Read"), pausedRead, Hook("PostToolUse", 2, "Read"),
                Hook("PreToolUse", 3, "Bash"), Hook("PostToolUse", 4, "Bash"), Hook("Notification", 60, type: "idle_prompt")).State);
        // Nouveau message, ou redémarrage : le tour reprend.
        Assert.Equal(SessionState.Running,
            Apply(Hook("UserPromptSubmit"), paused, Hook("PostToolUse", 3, "Bash"), Hook("UserPromptSubmit", 4), Hook("PostToolUse", 5, "Bash")).State);
        Assert.Equal(SessionState.Running,
            Apply(Hook("UserPromptSubmit"), paused, Hook("SessionStart", 4, source: "resume"), Hook("UserPromptSubmit", 5), Hook("PreToolUse", 6, "Read")).State);
        // Sous-agent en arrière-plan arrêté à son tour par la pause, puis tour relancé par sa fin sans UserPromptSubmit :
        // la session reste arrêtée.
        Assert.Equal(SessionState.Finished,
            Apply(Hook("UserPromptSubmit"), paused, Hook("PreToolUse", 4, "Read", agent: "a1"),
                Hook("PreToolUse", 4, "Read", agent: "a1") with { Event = RelayPause.Event }, Hook("PostToolUse", 5, "Read", agent: "a1"),
                Hook("Stop", 6), Hook("PreToolUse", 7, "Bash", agent: "a2")).State);
    }

    private static RelayEvent Prompt(string prompt, int seconds = 0) =>
        RelayEvent.FromHookInput(JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["hook_event_name"] = "UserPromptSubmit",
            ["prompt"] = prompt,
        }), Start.AddSeconds(seconds))!;

    [Fact]
    public void Subagent_end_delivered_as_a_prompt_keeps_the_pause()
    {
        // Relevé le 2026-11-20 : sous-agent en arrière-plan arrêté par la pause, sa fin remise à la session principale
        // par UserPromptSubmit retirait la pause, et Claude relançait l'agent par SendMessage.
        var notification = Prompt("<task-notification>\n<task-id>ae680e58054732e0b</task-id>\n<status>completed</status>\n</task-notification>", 5);
        Assert.True(notification.IsNotification);
        Assert.True(Prompt("[SYSTEM NOTIFICATION - NOT USER INPUT]\n<task-notification>").IsNotification);
        Assert.True(Prompt("<agent-message from=\"a1\">fini</agent-message>").IsNotification);
        Assert.False(Prompt("continue").IsNotification);
        Assert.False(RelayPause.EndsAt(notification));
        Assert.True(RelayPause.StopsAt(notification));
        Assert.True(RelayPause.EndsAt(Prompt("continue")));
        // Copie dans le fichier des événements : la source est gardée.
        Assert.True(RelayEvent.FromLine(notification.ToLine())!.IsNotification);

        var agentPaused = Hook("PreToolUse", 4, "Bash", agent: "a1") with { Event = RelayPause.Event };
        Assert.Equal(SessionState.Finished,
            Apply(Hook("UserPromptSubmit"), Hook("Stop", 2), agentPaused, notification, notification with { Event = RelayPause.Event }).State);
    }

    [Fact]
    public void Pause_is_removed_by_a_new_prompt_or_a_restart_only()
    {
        Assert.True(RelayPause.EndsAt(Hook("UserPromptSubmit")));
        Assert.True(RelayPause.EndsAt(Hook("SessionStart", source: "clear")));
        Assert.True(RelayPause.EndsAt(Hook("SessionStart", source: "resume")));
        Assert.False(RelayPause.EndsAt(Hook("SessionStart", source: "compact")));
        Assert.False(RelayPause.EndsAt(Hook("Stop")));
        Assert.False(RelayPause.EndsAt(Hook("PreToolUse", tool: "Bash")));
        Assert.False(RelayPause.EndsAt(Hook("UserPromptSubmit", agent: "a1")));
    }

    [Fact]
    public void Pause_file_stops_tool_hooks_only()
    {
        var folder = Path.Combine(Path.GetTempPath(), "haictor-pause-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(RelayPause.IsRequested(folder));
            RelayPause.Set(folder, true);
            Assert.True(RelayPause.IsRequested(folder));
            new PermissionRequests(folder).Clear();
            Assert.False(RelayPause.IsRequested(folder));
            RelayPause.Set(folder, false);

            Assert.True(RelayPause.StopsAt(Hook("PreToolUse")) && RelayPause.StopsAt(Hook("PostToolUse"))
                && RelayPause.StopsAt(Hook("PostToolUseFailure")));
            Assert.False(RelayPause.StopsAt(Hook("Stop")) || RelayPause.StopsAt(Hook("PermissionRequest"))
                || RelayPause.StopsAt(Hook("UserPromptSubmit")));
            using var output = JsonDocument.Parse(RelayPause.HookOutput());
            Assert.False(output.RootElement.GetProperty("continue").GetBoolean());
            Assert.Equal(RelayPause.StopReason, output.RootElement.GetProperty("stopReason").GetString());
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Nothing_known_before_the_first_hook()
        => Assert.Equal(new HookSnapshot(null, null, false), Apply());

    [Fact]
    public void Prompt_then_tool_then_stop()
    {
        // Lancement sans message : rien en cours.
        Assert.Equal(new HookSnapshot(SessionState.Idle, Start, false), Apply(Hook("SessionStart", source: "startup")));
        Assert.Equal(SessionState.Running, Apply(Hook("SessionStart"), Hook("UserPromptSubmit", 1)).State);
        Assert.Equal(SessionState.Running, Apply(Hook("UserPromptSubmit"), Hook("PreToolUse", 2, "Bash")).State);
        // Fin du tour : réponse finie, pas une attente.
        Assert.Equal(
            new HookSnapshot(SessionState.Finished, Start.AddSeconds(3), false),
            Apply(Hook("UserPromptSubmit"), Hook("PreToolUse", 2, "Bash"), Hook("PostToolUse", 2, "Bash"), Hook("Stop", 3)));
        Assert.Equal(SessionState.Finished, Apply(Hook("UserPromptSubmit"), Hook("StopFailure", 3)).State);
    }

    [Fact]
    public void Question_tools_and_question_notifications_wait_for_the_user()
    {
        Assert.Equal(
            new HookSnapshot(SessionState.WaitingForInput, Start.AddSeconds(1), false, Question: true),
            Apply(Hook("UserPromptSubmit"), Hook("PreToolUse", 1, "AskUserQuestion")));
        Assert.False(Apply(Hook("PreToolUse", 1, "AskUserQuestion"), Hook("PostToolUse", 2, "AskUserQuestion")).Question);
        // Suite relevée sur Claude Code 2.1 : la question passe aussi par le hook et la notification d'autorisation.
        Assert.Equal(
            new HookSnapshot(SessionState.WaitingForInput, Start.AddSeconds(1), false, Question: true),
            Apply(Hook("UserPromptSubmit"), Hook("PreToolUse", 1, "AskUserQuestion"), Hook("PermissionRequest", 1, "AskUserQuestion"),
                Hook("Notification", 7, type: "permission_prompt")));
        Assert.Equal(
            new HookSnapshot(SessionState.WaitingForInput, Start.AddSeconds(1), false, Question: true),
            Apply(Hook("UserPromptSubmit"), Hook("Notification", 1, type: "elicitation_dialog")));
        Assert.Equal(SessionState.Running, Apply(Hook("UserPromptSubmit"), Hook("Notification", 1, type: "auth_success")).State);
    }

    [Fact]
    public void Idle_reminder_changes_nothing()
        => Assert.Equal(
            new HookSnapshot(SessionState.Finished, Start.AddSeconds(3), false),
            Apply(Hook("UserPromptSubmit"), Hook("Stop", 3), Hook("Notification", 60, type: "idle_prompt")));

    [Fact]
    public void Clear_gives_the_new_claude_session()
    {
        var cleared = Guid.NewGuid();
        var start = RelayEvent.FromHookInput(RelayInputs.Hook("SessionStart", source: "clear", session: cleared.ToString()), Start)!;
        Assert.Equal(new HookSnapshot(SessionState.Idle, Start, false, ClearedTo: cleared), Apply(Hook("UserPromptSubmit"), start));
        Assert.Null(Apply(Hook("SessionStart", source: "resume")).ClearedTo);
    }

    [Fact]
    public void Compaction_does_not_end_the_turn()
        => Assert.Equal(SessionState.Running, Apply(Hook("UserPromptSubmit"), Hook("SessionStart", 1, source: "compact")).State);

    [Fact]
    public void Permission_pending_until_the_tool_result()
    {
        var request = Hook("PermissionRequest", 2, "Bash");
        Assert.True(Apply(Hook("PreToolUse", 1, "Bash"), request).PermissionPending);
        Assert.False(Apply(Hook("PreToolUse", 1, "Bash"), request, Hook("PostToolUse", 3, "Bash")).PermissionPending);
        Assert.False(Apply(Hook("PreToolUse", 1, "Bash"), request, Hook("PostToolUseFailure", 3, "Bash")).PermissionPending);
        Assert.True(Apply(Hook("PreToolUse", 1, "Bash"), request, Hook("PostToolUse", 3, "Read")).PermissionPending);
        Assert.False(Apply(request, Hook("PreToolUse", 3, "Read")).PermissionPending);
        Assert.False(Apply(request, Hook("Stop", 3)).PermissionPending);
        Assert.False(Apply(request, Hook("UserPromptSubmit", 3)).PermissionPending);
    }

    [Fact]
    public void Permission_notification_is_a_fallback_without_duplicate()
    {
        Assert.True(Apply(Hook("Notification", 1, type: "permission_prompt")).PermissionPending);
        // Demande et notification de la même attente : un seul résultat d'outil la lève.
        Assert.False(Apply(
            Hook("PermissionRequest", 1, "Bash"),
            Hook("Notification", 1, type: "permission_prompt"),
            Hook("PostToolUse", 2, "Bash")).PermissionPending);
    }

    [Fact]
    public void Permissions_are_tracked_per_agent()
    {
        var snapshot = Apply(
            Hook("PermissionRequest", 1, "Bash", agent: "a1"),
            Hook("PermissionRequest", 1, "Bash"),
            Hook("PreToolUse", 2, "Read", agent: "a1"));
        Assert.True(snapshot.PermissionPending);
        Assert.False(Apply(Hook("PermissionRequest", 1, "Bash", agent: "a1"), Hook("PostToolUse", 2, "Bash", agent: "a1")).PermissionPending);
    }
}

public class SessionActivityTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);

    private static TranscriptSnapshot Transcript(SessionState state, int? seconds) =>
        new(state, null, 1000, SessionTranscript.DefaultContextWindow, [], []) { StateAt = seconds is { } s ? Start.AddSeconds(s) : null };

    private static HookSnapshot Hooks(SessionState state, int seconds, bool question = false) =>
        new(state, Start.AddSeconds(seconds), false, question);

    [Fact]
    public void Idle_until_a_source_is_read_unless_a_message_is_waiting_to_be_sent()
    {
        Assert.Equal(SessionState.Idle, new SessionActivity().State);
        Assert.Equal(SessionState.Idle, new SessionActivity(new HookSnapshot(null, null, false), Transcript(SessionState.Idle, null)).State);
        // Démarrage avec un message en attente : en cours, même après le hook SessionStart.
        var started = Hooks(SessionState.Idle, 2);
        Assert.Equal(SessionState.Running, new SessionActivity { Starting = true }.State);
        Assert.Equal(SessionState.Running, new SessionActivity(started) { Starting = true }.State);
        Assert.Equal(SessionState.Idle, new SessionActivity(started).State);
    }

    [Fact]
    public void Latest_source_wins()
    {
        var hooks = Hooks(SessionState.Finished, 5);
        Assert.Equal(SessionState.Finished, new SessionActivity(hooks, Transcript(SessionState.Running, 4)).State);
        Assert.Equal(SessionState.Running, new SessionActivity(hooks, Transcript(SessionState.Running, 6)).State);
        Assert.Equal(SessionState.Finished, new SessionActivity(hooks).State);
        Assert.Equal(SessionState.Running, new SessionActivity(Transcript: Transcript(SessionState.Running, 1)).State);
    }

    [Fact]
    public void Transcript_lines_before_the_launch_are_ignored()
    {
        // Reprise : la dernière ligne (fin d'un tour d'hier) ne dit rien de la session relancée.
        var activity = new SessionActivity(Transcript: Transcript(SessionState.Finished, 1)) { StartedAt = Start.AddSeconds(10) };
        Assert.Equal(SessionState.Idle, activity.State);
        Assert.Equal(SessionState.Finished, (activity with { Transcript = Transcript(SessionState.Finished, 11) }).State);
    }

    [Fact]
    public void Sent_message_is_work_until_acknowledged_or_expired()
    {
        var sent = new SessionActivity(Hooks(SessionState.Finished, 5)) { PromptSentAt = Start.AddSeconds(8) };
        Assert.Equal(SessionState.Running, sent.StateAt(Start.AddSeconds(9)));
        // Commande locale sans trace dans les hooks : de nouveau la réponse précédente une fois le délai passé.
        Assert.Equal(SessionState.Finished, sent.StateAt(Start.AddSeconds(8) + SessionActivity.PromptAcknowledgeDelay));
        // Hook plus récent que l'envoi : il fait foi.
        var answered = sent with { Hooks = Hooks(SessionState.Finished, 9) };
        Assert.Equal(SessionState.Finished, answered.StateAt(Start.AddSeconds(9)));
    }

    [Fact]
    public void Finished_reply_becomes_idle_once_seen()
    {
        var finished = new SessionActivity(Hooks(SessionState.Finished, 5));
        Assert.Equal(SessionState.Finished, (finished with { SeenAt = Start.AddSeconds(4) }).State);
        Assert.Equal(SessionState.Idle, (finished with { SeenAt = Start.AddSeconds(5) }).State);
        // Une question reste en attente même vue.
        var question = new SessionActivity(Hooks(SessionState.WaitingForInput, 5, question: true));
        Assert.Equal(SessionState.WaitingForInput, (question with { SeenAt = Start.AddSeconds(6) }).State);
    }

    [Fact]
    public void Background_work_keeps_the_session_running()
    {
        var subagent = new SubagentInfo("a1", "abc", "Analyse", Start.AddSeconds(2), null, SubagentState.Running);
        var transcript = Transcript(SessionState.Finished, 3) with { Subagents = [subagent] };
        var activity = new SessionActivity(Hooks(SessionState.Finished, 3), transcript)
        {
            StartedAt = Start,
            SeenAt = Start.AddSeconds(4),
        };
        Assert.Equal(SessionState.Running, activity.State);
        // Commande lancée en arrière-plan.
        var command = Transcript(SessionState.Finished, 3) with { BackgroundCommandsStartedAt = [Start.AddSeconds(2)] };
        Assert.Equal(SessionState.Running, (activity with { Transcript = command }).State);
        // Sous-agent d'un lancement précédent, jamais fini : sans effet.
        Assert.Equal(SessionState.Idle, (activity with { StartedAt = Start.AddSeconds(3) }).State);
    }

    [Fact]
    public void Work_follows_the_hooks_never_the_screen()
    {
        var finished = new SessionActivity(Hooks(SessionState.Finished, 5), Transcript(SessionState.Finished, 5)) { Screen = new TerminalScreen(InputBox: true) };
        Assert.False(finished.IsWorkingAt(Start.AddSeconds(60)));
        Assert.True((finished with { Hooks = Hooks(SessionState.Running, 7) }).IsWorkingAt(Start.AddSeconds(8)));
        // Question posée dans le terminal : pas de travail.
        Assert.False((finished with { Hooks = Hooks(SessionState.Running, 7), Screen = new TerminalScreen(Menu: true) }).IsWorkingAt(Start.AddSeconds(8)));
    }

    [Fact]
    public void Setup_screen_waits_even_while_starting()
    {
        var starting = new SessionActivity { Starting = true, Screen = new TerminalScreen() { Setup = true } };
        Assert.Equal(SessionState.WaitingForInput, starting.State);
        Assert.Equal(Core.Notifications.WaitReason.Question, starting.WaitReason);
        Assert.Equal(SessionState.Running, (starting with { Screen = new TerminalScreen() }).State);
    }

    [Fact]
    public void Pending_permission_always_waits()
    {
        var hooks = new HookSnapshot(SessionState.Running, Start, true);
        Assert.Equal(SessionState.WaitingForInput, new SessionActivity(hooks, Transcript(SessionState.Running, 9)).State);
    }

    [Fact]
    public void Status_line_context_is_preferred()
    {
        var transcript = Transcript(SessionState.Running, 1);
        Assert.Equal(0.5, new SessionActivity(Transcript: transcript).ContextPercent);
        Assert.Equal(45.4, new SessionActivity(null, transcript, StatusLineData.Parse(RelayInputs.Status)).ContextPercent);
    }

    [Fact]
    public void Context_is_measured_against_the_auto_compact_window()
    {
        var status = StatusLineData.Parse("""
            {"context_window":{"context_window_size":1000000,"used_percentage":10,
             "current_usage":{"input_tokens":2,"output_tokens":99,"cache_creation_input_tokens":998,"cache_read_input_tokens":99000}}}
            """)!;
        Assert.Equal((100_000L, 1_000_000L), (status.ContextTokens, status.ContextWindowSize));
        var activity = new SessionActivity(Status: status);
        Assert.Equal(10.0, activity.ContextPercent);
        Assert.Equal(50.0, (activity with { AutoCompactWindows = Windows(200_000) }).ContextPercent);
        Assert.Equal(50.0, (activity with { AutoCompactWindows = Windows(200_000) }).StatusContextPercent);
        // Fenêtre de compactage plus grande que celle du modèle : sans effet.
        Assert.Equal(10.0, (activity with { AutoCompactWindows = Windows(2_000_000) }).ContextPercent);
        // Sans barre d'état, le .jsonl est rapporté à la même fenêtre.
        var transcript = Transcript(SessionState.Running, 1) with { ContextTokens = 100_000, ContextWindow = SessionTranscript.LongContextWindow };
        Assert.Equal(50.0, new SessionActivity(Transcript: transcript) { AutoCompactWindows = Windows(200_000) }.ContextPercent);
    }

    private static AutoCompactWindows Windows(long general) => new(general, new Dictionary<string, long>());

    [Fact]
    public void Context_is_measured_against_the_auto_compact_window_of_the_model()
    {
        var status = StatusLineData.Parse("""
            {"model":{"id":"claude-opus-5-5","display_name":"Opus 5.5"},
             "context_window":{"context_window_size":1000000,"used_percentage":15,
             "current_usage":{"input_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":150000}}}
            """)!;
        Assert.Equal("claude-opus-5-5", status.ModelId);
        var windows = new AutoCompactWindows(null, new Dictionary<string, long> { ["claude-opus-5-5"] = 200_000 });
        Assert.Equal(75.0, new SessionActivity(Status: status) { AutoCompactWindows = windows }.ContextPercent);
        Assert.Equal(15.0, new SessionActivity(Status: status with { ModelId = "claude-sonnet-5-5" }) { AutoCompactWindows = windows }.ContextPercent);
    }

    [Fact]
    public void Transcript_dates_its_state()
    {
        var transcript = new SessionTranscript();
        Assert.Null(transcript.Snapshot().StateAt);
        transcript.Apply(TranscriptLines.Prompt("Bonjour", 3));
        Assert.Equal(TranscriptLines.Start.AddSeconds(3), transcript.Snapshot().StateAt);
        transcript.Apply(TranscriptLines.Assistant("end_turn", 10, 7));
        Assert.Equal(TranscriptLines.Start.AddSeconds(7), transcript.Snapshot().StateAt);
        transcript.Reset();
        Assert.Null(transcript.Snapshot().StateAt);
    }
}

public class RelayMonitorTests
{
    [Fact]
    public void Follows_hooks_and_status_line()
    {
        using var temp = new TempDirectory();
        using var monitor = new RelayMonitor(temp.Path, Timeout.InfiniteTimeSpan);
        var snapshots = new List<RelaySnapshot>();
        monitor.Changed += (_, snapshot) => snapshots.Add(snapshot);
        var events = Path.Combine(temp.Path, RelayFiles.EventsFileName);
        var at = new DateTimeOffset(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);

        monitor.Refresh();
        var first = Assert.Single(snapshots);
        Assert.Equal(new HookSnapshot(null, null, false), first.Hooks);
        Assert.Null(first.Status);
        Assert.Empty(first.Permissions);

        File.AppendAllText(events, new RelayEvent(at, "UserPromptSubmit").ToLine() + "\n" + new RelayEvent(at, "PermissionRequest", Tool: "Bash").ToLine() + "\n");
        monitor.Refresh();
        Assert.True(snapshots[^1].Hooks.PermissionPending);

        monitor.Refresh();
        Assert.Equal(2, snapshots.Count);

        File.WriteAllText(Path.Combine(temp.Path, RelayFiles.StatusFileName), RelayInputs.Status);
        monitor.Refresh();
        Assert.Equal(45.4, snapshots[^1].Status!.Data.ContextPercent);

        File.WriteAllText(events, "");
        monitor.Refresh();
        Assert.Equal(new HookSnapshot(null, null, false), snapshots[^1].Hooks);

        var request = RelayPermission.FromHookInput(RelayInputs.Permission(), "p1", at, Environment.ProcessId)!;
        File.WriteAllText(RelayPermission.RequestFile(temp.Path, request.Id), request.ToJson());
        monitor.Refresh();
        Assert.Equal([request], snapshots[^1].Permissions);

        var count = snapshots.Count;
        monitor.Refresh();
        Assert.Equal(count, snapshots.Count);

        monitor.Permissions.Release(request);
        monitor.Refresh();
        Assert.Empty(snapshots[^1].Permissions);
    }

    [Fact]
    public void Requests_settled_elsewhere_are_released()
    {
        using var temp = new TempDirectory();
        using var monitor = new RelayMonitor(temp.Path, Timeout.InfiniteTimeSpan);
        var snapshots = new List<RelaySnapshot>();
        monitor.Changed += (_, snapshot) => snapshots.Add(snapshot);
        var events = Path.Combine(temp.Path, RelayFiles.EventsFileName);
        var at = new DateTimeOffset(2026, 11, 17, 8, 0, 0, TimeSpan.Zero);
        RelayPermission Request(string id, string tool, string? agent = null)
        {
            var request = new RelayPermission(id, at, Environment.ProcessId, tool, agent, null, null);
            File.WriteAllText(RelayPermission.RequestFile(temp.Path, id), request.ToJson());
            return request;
        }
        void Hook(RelayEvent hook) => File.AppendAllText(events, hook.ToLine() + "\n");

        var question = Request("q", "AskUserQuestion");
        var subagentQuestion = Request("s", "AskUserQuestion", "agent1");
        var bash = Request("b", "Bash");
        // Résultat d'un appel précédent : la question en cours reste.
        Hook(new RelayEvent(at.AddSeconds(-5), "PostToolUse", Tool: "AskUserQuestion"));
        // Un autre Bash terminé en parallèle ne règle pas la demande.
        Hook(new RelayEvent(at.AddSeconds(1), "PostToolUse", Tool: "Bash"));
        monitor.Refresh();
        Assert.Equal(["b", "q", "s"], snapshots[^1].Permissions.Select(r => r.Id).Order());

        // Question répondue dans l'application Claude : sa carte disparaît, le relais est libéré.
        Hook(new RelayEvent(at.AddSeconds(2), "PostToolUse", Tool: "AskUserQuestion"));
        monitor.Refresh();
        Assert.Equal(["b", "s"], snapshots[^1].Permissions.Select(r => r.Id).Order());
        Assert.False(File.Exists(RelayPermission.RequestFile(temp.Path, question.Id)));

        // Fin du tour : les demandes de la session principale sont réglées, pas celles d'un sous-agent en arrière-plan.
        Hook(new RelayEvent(at.AddSeconds(3), "Stop"));
        monitor.Refresh();
        Assert.Equal([subagentQuestion], snapshots[^1].Permissions);
        Assert.False(File.Exists(RelayPermission.RequestFile(temp.Path, bash.Id)));
    }

    [Fact]
    public void Latest_status_of_all_sessions()
    {
        using var temp = new TempDirectory();
        Assert.Null(StatusFile.Latest(Path.Combine(temp.Path, "absent")));
        var old = Directory.CreateDirectory(Path.Combine(temp.Path, Guid.NewGuid().ToString("N"))).FullName;
        var recent = Directory.CreateDirectory(Path.Combine(temp.Path, Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(old, RelayFiles.StatusFileName), RelayInputs.Status.Replace("23.4", "10"));
        File.WriteAllText(Path.Combine(recent, RelayFiles.StatusFileName), RelayInputs.Status);
        File.SetLastWriteTimeUtc(Path.Combine(old, RelayFiles.StatusFileName), DateTime.UtcNow.AddHours(-1));

        Assert.Equal(23.4, StatusFile.Latest(temp.Path)!.Data.FiveHour!.UsedPercent);
    }
}

public class ClaudeSessionSettingsTests
{
    [Fact]
    public void Commands_are_quoted_for_git_bash()
    {
        Assert.Equal("'C:/Program Files/HAICtor/HAICtor.Relay.exe' hook", ClaudeSessionSettings.Command(@"C:\Program Files\HAICtor\HAICtor.Relay.exe", "hook"));
        Assert.Equal(@"'D:/l'\''outil/HAICtor.Relay.exe' status", ClaudeSessionSettings.Command(@"D:\l'outil\HAICtor.Relay.exe", "status"));
    }

    [Fact]
    public void Declares_status_line_and_every_hook()
    {
        using var document = JsonDocument.Parse(ClaudeSessionSettings.Json(@"C:\HAICtor\HAICtor.Relay.exe"));
        var root = document.RootElement;

        var statusLine = root.GetProperty("statusLine");
        Assert.Equal("command", statusLine.GetProperty("type").GetString());
        Assert.Equal("'C:/HAICtor/HAICtor.Relay.exe' status", statusLine.GetProperty("command").GetString());
        var hooks = root.GetProperty("hooks");
        Assert.Equal(HookActivity.Events, hooks.EnumerateObject().Select(p => p.Name));
        foreach (var hook in hooks.EnumerateObject())
        {
            var command = Assert.Single(Assert.Single(hook.Value.EnumerateArray()).GetProperty("hooks").EnumerateArray());
            Assert.Equal("'C:/HAICtor/HAICtor.Relay.exe' hook", command.GetProperty("command").GetString());
        }
        var voice = root.GetProperty("voice");
        Assert.Equal((true, "hold", false), (voice.GetProperty("enabled").GetBoolean(), voice.GetProperty("mode").GetString(),
            voice.GetProperty("autoSubmit").GetBoolean()));
        Assert.False(root.TryGetProperty("language", out _));

        using var french = JsonDocument.Parse(ClaudeSessionSettings.Json(@"C:\HAICtor\HAICtor.Relay.exe", "french"));
        Assert.Equal("french", french.RootElement.GetProperty("language").GetString());
    }

    [Fact]
    public void Prepared_only_when_the_relay_exists()
    {
        using var temp = new TempDirectory();
        var settings = Path.Combine(temp.Path, "local", "claude-settings.json");
        var relay = Path.Combine(temp.Path, RelayFiles.ExecutableName);

        Assert.Null(ClaudeSessionSettings.Prepare(settings, relay));
        Assert.False(File.Exists(settings));

        File.WriteAllText(relay, "");
        Assert.Equal(settings, ClaudeSessionSettings.Prepare(settings, relay));
        Assert.Equal(ClaudeSessionSettings.Json(relay), File.ReadAllText(settings));
    }
}

public class UsageTrackerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);

    private static StatusReading Reading(double fiveHour, int readSeconds, double? sevenDay = null) => new(
        new StatusLineData(null, null, new UsageWindow(fiveHour, Now.AddHours(2)), sevenDay is { } week ? new UsageWindow(week, Now.AddDays(3)) : null),
        Now.AddSeconds(readSeconds));

    [Fact]
    public void Unknown_until_a_reading_gives_the_limits()
    {
        var tracker = new UsageTracker();
        tracker.Update(new StatusReading(new StatusLineData("Opus", 10, null, null), Now));
        Assert.Null(tracker.Current(Now)?.FiveHour);
        Assert.Null(tracker.Current(Now)?.SevenDay);
    }

    [Fact]
    public void Latest_reading_of_any_session_wins()
    {
        var tracker = new UsageTracker();
        var changes = 0;
        tracker.Changed += (_, _) => changes++;

        tracker.Update(Reading(20, 10, 50));
        tracker.Update(Reading(15, 5));
        tracker.Update(Reading(30, 20));
        tracker.Update(Reading(30, 30));

        Assert.Equal(new UsageGauge(30, Now.AddHours(2)), tracker.Current(Now)?.FiveHour);
        Assert.Equal(new UsageGauge(50, Now.AddDays(3)), tracker.Current(Now)?.SevenDay);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Passed_reset_shows_zero_without_time()
    {
        var tracker = new UsageTracker();
        tracker.Update(Reading(80, 0));
        Assert.Equal(new UsageGauge(0, null), tracker.Current(Now.AddHours(3))?.FiveHour);
    }
}

public class UsageBarViewModelTests
{
    [Fact]
    public void Hidden_until_known_then_shows_percent_and_reset()
    {
        var now = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 13)));
        var tracker = new UsageTracker();
        using var bar = new UsageBarViewModel(tracker, () => now);
        Assert.False(bar.IsVisible);
        Assert.False(bar.FiveHour.IsVisible);

        tracker.Update(new StatusReading(new StatusLineData(null, null, new UsageWindow(23.4, now.AddHours(2).AddMinutes(30)), null), now));

        Assert.True(bar.IsVisible);
        Assert.True(bar.FiveHour.IsVisible);
        Assert.False(bar.SevenDay.IsVisible);
        Assert.Equal(23.4, bar.FiveHour.Percent);
        Assert.Contains("23", bar.FiveHour.PercentText);
        Assert.Contains("11:30", bar.FiveHour.ResetText);
    }

    [Theory]
    [InlineData(0, UsageLevel.Normal)]
    [InlineData(79.9, UsageLevel.Normal)]
    [InlineData(80, UsageLevel.Warning)]
    [InlineData(89.9, UsageLevel.Warning)]
    [InlineData(90, UsageLevel.Critical)]
    [InlineData(100, UsageLevel.Critical)]
    public void Gauge_turns_yellow_then_red(double percent, UsageLevel expected)
    {
        var gauge = new UsageGaugeViewModel("5 h");
        gauge.Update(new UsageGauge(percent, null), DateTimeOffset.Now);
        Assert.Equal(expected, gauge.Level);
    }

    [Fact]
    public void Reset_time_shows_the_day_when_not_today()
    {
        var now = new DateTimeOffset(2026, 11, 13, 9, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 13)));
        Assert.Equal("09:30", UsageGaugeViewModel.TimeText(now.AddMinutes(30), now));
        var other = now.AddDays(2).AddHours(5);
        Assert.Equal(other.ToLocalTime().ToString("ddd HH:mm", CultureInfo.CurrentCulture), UsageGaugeViewModel.TimeText(other, now));
    }
}
