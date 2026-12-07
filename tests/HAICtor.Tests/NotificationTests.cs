using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Relay;

namespace HAICtor.Tests;

/// <summary>Décision des notifications de sessions en attente : quand prévenir, quel texte. Rien n'est affiché.</summary>
public sealed class NotificationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private bool _enabled = true;
    private Guid? _inView;

    private WaitingNotifier Create() => new(() => _enabled, id => id == _inView);

    /// <summary>Session vue une première fois en cours, puis passée en attente à <paramref name="seconds"/>.</summary>
    private static void RunThenWait(WaitingNotifier notifier, Guid id, string name, WaitReason reason, double seconds = 0)
    {
        notifier.Update(id, name, SessionState.Running, reason, T0);
        notifier.Update(id, name, SessionState.WaitingForInput, reason, T0.AddSeconds(seconds));
    }

    [Fact]
    public void One_notification_per_wait_after_the_settle_delay()
    {
        var notifier = Create();
        RunThenWait(notifier, A, "Scierie", WaitReason.Finished);
        Assert.Equal(T0 + WaitingNotifier.SettleDelay, notifier.DueAt);
        Assert.Null(notifier.Flush(T0.AddSeconds(1)));

        var alert = notifier.Flush(T0.AddSeconds(2));
        Assert.Equal(new WaitingAlert(A, "Scierie", "Claude Code has finished and is waiting for your reply."), alert);
        Assert.Null(notifier.DueAt);

        // Toujours en attente (notification idle_prompt, relecture du .jsonl) : rien de plus.
        notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Finished, T0.AddSeconds(3));
        Assert.Null(notifier.DueAt);
    }

    [Fact]
    public void A_long_wait_is_reminded_once_with_its_duration()
    {
        var reminder = TimeSpan.FromMinutes(10);
        var notifier = new WaitingNotifier(() => _enabled, id => id == _inView, () => reminder);
        RunThenWait(notifier, A, "Scierie", WaitReason.Permission);
        Assert.NotNull(notifier.Flush(T0.AddSeconds(2)));
        Assert.Equal(T0 + reminder, notifier.DueAt);

        Assert.Equal(new WaitingAlert(A, "Scierie", "Claude Code is waiting for your permission. Waiting for 10 min."),
            notifier.Flush(T0 + reminder));
        Assert.Null(notifier.DueAt);

        // Nouvelle attente : la relance repart de zéro ; session sous les yeux à l'échéance : relance écartée.
        var later = T0.AddMinutes(30);
        notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Permission, later);
        notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Question, later);
        Assert.NotNull(notifier.Flush(later.AddSeconds(2)));
        Assert.Equal(later + reminder, notifier.DueAt);
        _inView = A;
        Assert.Null(notifier.Flush(later + reminder));
        Assert.Null(notifier.DueAt);

        reminder = TimeSpan.Zero;
        notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Permission, later.AddMinutes(20));
        notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Question, later.AddMinutes(20));
        notifier.Flush(later.AddMinutes(21));
        Assert.Null(notifier.DueAt);
    }

    [Fact]
    public void Finished_reply_is_notified_unless_seen_before_the_delay()
    {
        var notifier = Create();
        notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Question, T0);
        notifier.Update(A, "Scierie", SessionState.Finished, WaitReason.Question, T0);
        Assert.Equal(new WaitingAlert(A, "Scierie", "Claude Code has finished and is waiting for your reply."),
            notifier.Flush(T0 + WaitingNotifier.SettleDelay));

        // Réponse vue (pastille grise) avant la fin du délai : plus de notification.
        notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Finished, T0.AddSeconds(10));
        notifier.Update(A, "Scierie", SessionState.Finished, WaitReason.Finished, T0.AddSeconds(11));
        notifier.Update(A, "Scierie", SessionState.Idle, WaitReason.Finished, T0.AddSeconds(12));
        Assert.Null(notifier.DueAt);
    }

    [Fact]
    public void Nothing_at_launch_nor_for_a_wait_that_ends_before_the_delay()
    {
        var notifier = Create();
        notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Finished, T0);
        Assert.Null(notifier.DueAt);

        notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Finished, T0);
        notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Permission, T0);
        notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Finished, T0.AddSeconds(0.5));
        Assert.Null(notifier.Flush(T0.AddSeconds(10)));

        RunThenWait(notifier, B, "Pupitre", WaitReason.Finished);
        notifier.Forget(B);
        Assert.Null(notifier.DueAt);
    }

    [Fact]
    public void Menu_of_an_idle_session_is_notified_not_its_first_state()
    {
        // Confiance du dossier, /model : choix demandé dans le terminal sans tour en cours.
        var notifier = Create();
        notifier.Update(A, "Scierie", SessionState.Idle, WaitReason.Finished, T0);
        notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Question, T0);
        Assert.Equal(new WaitingAlert(A, "Scierie", "Claude Code is asking you a question."), notifier.Flush(T0 + WaitingNotifier.SettleDelay));

        // Une réponse finie reste signalée seulement après un tour en cours.
        notifier.Update(A, "Scierie", SessionState.Finished, WaitReason.Finished, T0.AddSeconds(5));
        Assert.Null(notifier.DueAt);
    }

    [Fact]
    public void Not_shown_when_disabled_or_when_the_session_is_in_view()
    {
        var notifier = Create();
        _enabled = false;
        RunThenWait(notifier, A, "Scierie", WaitReason.Finished);
        Assert.Null(notifier.DueAt);

        _enabled = true;
        _inView = B;
        RunThenWait(notifier, B, "Pupitre", WaitReason.Permission);
        Assert.Null(notifier.Flush(T0.AddSeconds(5)));
    }

    [Fact]
    public void Simultaneous_waits_are_grouped_and_open_the_permission_first()
    {
        var notifier = Create();
        RunThenWait(notifier, A, "Scierie", WaitReason.Finished);
        RunThenWait(notifier, B, "Pupitre", WaitReason.Question, 1);
        // Une session qui reste en attente prolonge le regroupement, au plus MaxDelay après la première.
        Assert.Equal(T0.AddSeconds(1) + WaitingNotifier.SettleDelay, notifier.DueAt);
        notifier.Update(B, "Pupitre", SessionState.WaitingForInput, WaitReason.Permission, T0.AddSeconds(1));

        var alert = notifier.Flush(T0.AddSeconds(3));
        Assert.Equal(new WaitingAlert(B, "HAICtor", "2 sessions are waiting for you: Scierie, Pupitre"), alert);
        Assert.Equal([WaitReason.Finished, WaitReason.Permission], alert!.Items.Select(item => item.Reason));
    }

    [Fact]
    public void Texts_follow_the_reason_and_the_language()
    {
        var notifier = Create();
        Localizer.Instance.SetLanguage(LanguageChoice.French);
        try
        {
            RunThenWait(notifier, A, new string('x', 80), WaitReason.Permission);
            var alert = notifier.Flush(T0.AddSeconds(5))!;
            Assert.Equal("Claude Code attend votre autorisation.", alert.Message);
            Assert.Equal(WaitingNotifier.MaxTitleLength, alert.Title.Length);

            // Long chemin coupé par le début : le projet et la session restent lisibles.
            RunThenWait(notifier, B, new string('g', 80) + " / Machine / Réglage", WaitReason.Question);
            var title = notifier.Flush(T0.AddSeconds(5))!.Title;
            Assert.Equal(WaitingNotifier.MaxTitleLength, title.Length);
            Assert.StartsWith("…", title);
            Assert.EndsWith(" / Machine / Réglage", title);

            notifier.Update(A, "Scierie", SessionState.Running, WaitReason.Finished, T0);
            notifier.Update(A, "Scierie", SessionState.WaitingForInput, WaitReason.Question, T0);
            Assert.Equal("Claude Code vous pose une question.", notifier.Flush(T0.AddSeconds(5))!.Message);
        }
        finally
        {
            Localizer.Instance.SetLanguage(LanguageChoice.English);
        }
    }

    [Fact]
    public void Wait_reason_comes_from_the_hooks()
    {
        static SessionActivity After(params RelayEvent[] hooks)
        {
            var activity = new HookActivity();
            foreach (var hook in hooks)
                activity.Apply(hook);
            return new SessionActivity(activity.Snapshot());
        }

        static RelayEvent Hook(string name, string? tool = null, string? type = null) => new(T0, name, Type: type, Tool: tool);

        Assert.Equal(WaitReason.Finished, After(Hook(HookActivity.UserPromptSubmit), Hook(HookActivity.Stop)).WaitReason);
        Assert.Equal(WaitReason.Question, After(Hook(HookActivity.PreToolUse, "AskUserQuestion")).WaitReason);
        Assert.Equal(WaitReason.Question, After(Hook(HookActivity.Notification, type: "elicitation_dialog")).WaitReason);
        Assert.Equal(WaitReason.Finished, After(Hook(HookActivity.Stop), Hook(HookActivity.Notification, type: "idle_prompt")).WaitReason);
        var permission = After(Hook(HookActivity.PreToolUse, "Bash"), Hook(HookActivity.PermissionRequest, "Bash"));
        Assert.Equal(SessionState.WaitingForInput, permission.State);
        Assert.Equal(WaitReason.Permission, permission.WaitReason);
        Assert.Equal(WaitReason.Finished, After(Hook(HookActivity.PreToolUse, "AskUserQuestion"), Hook(HookActivity.PostToolUse, "AskUserQuestion")).WaitReason);
    }
}
