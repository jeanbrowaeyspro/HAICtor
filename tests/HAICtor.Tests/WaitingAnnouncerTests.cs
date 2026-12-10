using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Audio;
using HAICtor.Core.Settings;
using HAICtor.Core.Speech;
using HAICtor.Notifications;

namespace HAICtor.Tests;

/// <summary>Annonce vocale : attente de la phrase du résumé, file d'attente, dictée, micro pris, sessions reparties.</summary>
public sealed class WaitingAnnouncerTests : IDisposable
{
    private readonly ChatViewModelTests.TestClock _clock = new(DateTimeOffset.UnixEpoch);
    private readonly FakeSpeech _speech = new();
    private readonly Dictionary<Guid, SpokenSession> _sessions = [];
    private readonly WaitingAnnouncer _announcer;
    private readonly HashSet<Guid> _inView = [];
    private bool _dictating;
    private bool _micBusy;

    public WaitingAnnouncerTests() =>
        _announcer = new WaitingAnnouncer(_speech, _clock, id => _sessions.GetValueOrDefault(id), id => _inView.Contains(id), () => true, () => _dictating, () => _micBusy, () => false);

    private WaitingItem Add(string name, WaitReason reason, TurnSummary? summary = null, TimeSpan? waited = null)
    {
        var id = Guid.NewGuid();
        _sessions[id] = new SpokenSession(name, true, summary);
        return new WaitingItem(id, name + " (chemin)", reason, waited);
    }

    [Fact]
    public void Waits_for_the_sentence_of_the_summary_then_speaks_it()
    {
        var item = Add("Chariot", WaitReason.Permission);
        _announcer.Announce([item]);
        Assert.Empty(_speech.Spoken);

        _sessions[item.SessionId] = _sessions[item.SessionId] with { Summary = new TurnSummary("a", "b") { Say = "veut supprimer le dossier build." } };
        _announcer.OnSummary(item.SessionId);
        var spoken = Assert.Single(_speech.Spoken);
        Assert.StartsWith("Chariot veut supprimer le dossier build", spoken);
        Assert.DoesNotContain("..", spoken);
    }

    [Fact]
    public void Speaks_a_fixed_text_after_the_timeout_and_never_waits_for_a_turn_end()
    {
        _announcer.Announce([Add("Fini", WaitReason.Finished)]);
        Assert.Contains("Fini", Assert.Single(_speech.Spoken));

        _announcer.Announce([Add("Question", WaitReason.Question)]);
        _speech.Finish();
        _clock.Advance(WaitingAnnouncer.SayTimeout - TimeSpan.FromSeconds(1));
        Assert.Single(_speech.Spoken);
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Contains("Question", _speech.Spoken[1]);
    }

    [Fact]
    public void Queue_speaks_one_at_a_time_and_drops_sessions_no_longer_waiting()
    {
        var first = Add("Un", WaitReason.Finished);
        var second = Add("Deux", WaitReason.Finished);
        var third = Add("Trois", WaitReason.Finished);
        _announcer.Announce([first]);
        _announcer.Announce([second]);
        _announcer.Announce([third]);
        Assert.True(_announcer.IsSpeaking);
        _sessions[second.SessionId] = _sessions[second.SessionId] with { Waiting = false };
        _speech.Finish();
        Assert.Equal(2, _speech.Spoken.Count);
        Assert.Contains("Trois", _speech.Spoken[1]);
        _speech.Finish();
        Assert.False(_announcer.IsSpeaking);
    }

    [Fact]
    public void Waits_for_the_end_of_a_dictation_and_gives_up_when_the_mic_is_busy()
    {
        _dictating = true;
        _announcer.Announce([Add("Un", WaitReason.Finished)]);
        _clock.Advance(WaitingAnnouncer.DictationPoll);
        Assert.Empty(_speech.Spoken);
        _dictating = false;
        _clock.Advance(WaitingAnnouncer.DictationPoll);
        Assert.Single(_speech.Spoken);
        _speech.Finish();

        _micBusy = true;
        _announcer.Announce([Add("Deux", WaitReason.Finished)]);
        Assert.Single(_speech.Spoken);
        Assert.False(_announcer.IsSpeaking);
    }

    [Fact]
    public void Does_not_announce_a_session_shown_in_the_active_window()
    {
        var shown = Add("Vu", WaitReason.Finished);
        var other = Add("Autre", WaitReason.Finished);
        _inView.Add(shown.SessionId);
        _announcer.Announce([shown, other]);
        var spoken = Assert.Single(_speech.Spoken);
        Assert.Contains("Autre", spoken);
        Assert.DoesNotContain("Vu", spoken);

        _speech.Finish();
        _inView.Clear();
        _announcer.Announce([shown]);
        Assert.Contains("Vu", _speech.Spoken[1]);
    }

    [Fact]
    public void Several_sessions_give_their_count_three_sentences_and_the_rest()
    {
        List<(WaitingItem, SpokenSession)> live = [.. Enumerable.Range(1, 5).Select(i => Add("S" + i, WaitReason.Finished)).Select(item => (item, _sessions[item.SessionId]))];
        var text = WaitingAnnouncer.Text(live);
        Assert.StartsWith("5 ", text);
        Assert.Contains("S3", text);
        Assert.DoesNotContain("S4", text);
        Assert.Contains("2", text[text.IndexOf("S3", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Risk_and_reminder_change_the_sentence()
    {
        var summary = new TurnSummary("a", "b") { Say = "veut lire le journal", Risk = PermissionRisk.Read };
        var read = WaitingAnnouncer.Sentence(Add("S", WaitReason.Permission), new SpokenSession("S", true, summary));
        var delete = WaitingAnnouncer.Sentence(Add("S", WaitReason.Permission), new SpokenSession("S", true, summary with { Risk = PermissionRisk.Delete }));
        var reminder = WaitingAnnouncer.Sentence(Add("S", WaitReason.Permission, waited: TimeSpan.FromMinutes(12)), new SpokenSession("S", true, summary with { Risk = null }));
        Assert.StartsWith("S veut lire le journal,", read);
        Assert.EndsWith("S veut lire le journal.", delete);
        Assert.NotEqual("S veut lire le journal.", delete);
        Assert.Contains("12", reminder);
        Assert.EndsWith("S veut lire le journal.", reminder);
        Assert.Contains("1", WaitingAnnouncer.Duration(TimeSpan.FromMinutes(75)));
        Assert.EndsWith(" 15", WaitingAnnouncer.Duration(TimeSpan.FromMinutes(75)));
    }

    [Fact]
    public void Announced_sessions_follow_the_setting()
    {
        WaitingItem[] items = [Add("A", WaitReason.Finished), Add("B", WaitReason.Question)];
        Assert.Empty(WaitingNotifications.Announced(items, AnnounceMode.None));
        Assert.Equal([items[1]], WaitingNotifications.Announced(items, AnnounceMode.Waits));
        Assert.Equal(items, WaitingNotifications.Announced(items, AnnounceMode.WaitsAndTurnEnds));
    }

    [Fact]
    public void Microphone_is_busy_only_when_another_application_uses_it()
    {
        const string own = @"C:\Program Files\HAICtor\HAICtor.exe";
        Assert.False(SystemAttention.MicrophoneBusy([("C:#Program Files#HAICtor#HAICtor.exe", 0), ("Teams", 133_000_000)], own));
        Assert.True(SystemAttention.MicrophoneBusy([("Microsoft.Teams_8wekyb3d8bbwe", 0)], own));
        Assert.True(SystemAttention.IsQuiet(6));
        Assert.False(SystemAttention.IsQuiet(5));
    }

    public void Dispose() => _announcer.Dispose();

    private sealed class FakeSpeech : ISpeech
    {
        private Action? _done;

        public List<string> Spoken { get; } = [];

        public void Speak(string text, Action done)
        {
            Spoken.Add(text);
            _done = done;
        }

        /// <summary>Fin de la lecture en cours.</summary>
        public void Finish()
        {
            var done = _done;
            _done = null;
            done?.Invoke();
        }
    }
}
