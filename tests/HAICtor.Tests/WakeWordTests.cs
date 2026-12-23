using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Speech;
using HAICtor.Core.Supervision;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Tests;

/// <summary>Réveil de la dictée par mot clé : grammaire, lecture du moteur, démarrage, arrêt, envoi, cas sans réveil.</summary>
public sealed class WakeWordTests : IWakeWordHost
{
    private readonly RecordingConsole _console = new();
    private readonly ChatViewModelTests.TestClock _clock = new(DateTimeOffset.UnixEpoch);
    private readonly ChatDictation _dictation;
    private readonly WakeWordController _controller;
    private readonly List<string> _actions = [];
    private string _draft = "";
    private bool _voiceSend;

    public WakeWordTests()
    {
        _dictation = new ClaudeDictation(_console, _clock, () => _draft, text => _draft = text);
        _dictation.Refresh(true);
        Dictation = _dictation;
        _controller = new WakeWordController(this, _clock, () => "HAICtor", () => 50, () => _voiceSend, french: true);
    }

    public bool IsSpeaking { get; set; }

    public bool MicrophoneBusy { get; set; }

    public ChatDictation? Dictation { get; set; }

    public ChatConversation? Conversation { get; set; }

    public IWakeWordSupervisor? Supervisor { get; set; }

    private sealed class FakeSupervisor : IWakeWordSupervisor
    {
        public bool IsActive { get; private set; }

        public bool IsAvailable { get; set; } = true;

        public void Toggle() => IsActive = !IsActive;
    }

    void IWakeWordHost.BringToFront() => _actions.Add("front");

    void IWakeWordHost.StartDictation()
    {
        _actions.Add("start");
        Dictation?.Start(_draft.Length);
    }

    /// <summary>Dictée de la session une fois relancée ; null : Claude Code tourne déjà, pas de relance.</summary>
    private ChatDictation? _relaunched;

    bool IWakeWordHost.Relaunch()
    {
        if (_relaunched is null)
            return false;
        _actions.Add("relaunch");
        Dictation = _relaunched;
        return true;
    }

    void IWakeWordHost.RemoveCommandWords(IReadOnlyList<string> words) => _draft = WakeWords.RemoveCommandWords(_draft, words);

    void IWakeWordHost.Send() => _actions.Add("send");

    void IWakeWordHost.PlayFailed() => _actions.Add("failed");

    private static TerminalScreen Screen(string text, bool listening = false) =>
        new(InputBox: true) { Dictation = text.Length == 0 && !listening ? null : new DictationScreen(text, listening, 2, false) };

    /// <summary>Texte final de Claude Code, puis saisie de Claude Code vidée : la dictée est finie.</summary>
    private void FinishDictation(string text)
    {
        _dictation.OnScreen(Screen(text));
        _dictation.OnScreen(Screen(""));
    }

    [Fact]
    public void Keyword_and_commands_are_written_as_the_engine_knows_them()
    {
        Assert.Equal("[\"hector\", \"stop\", \"hector envoie\", \"[unk]\"]", WakeWords.Grammar("HAICtor", french: true));
        Assert.Equal("[\"ok ordi\", \"stop\", \"ok ordi send\", \"[unk]\"]", WakeWords.Grammar("OK, Ordi !", french: false));
        Assert.Equal(["zebre"], WakeWords.Missing("Zèbre", new HashSet<string> { "hector" }));
        Assert.Equal(0.9, WakeWords.MinimumConfidence(0), 3);
        Assert.Equal(0.4, WakeWords.MinimumConfidence(100), 3);

        Assert.Equal(("hector", 0.8), WakeWords.Parse("{\"result\":[{\"conf\":0.8,\"word\":\"hector\"}],\"text\":\"hector\"}"));
        Assert.Equal(("[unk] stop", 0.95), WakeWords.Parse("{\"result\":[{\"conf\":0.3,\"word\":\"[unk]\"},{\"conf\":0.95,\"word\":\"stop\"}],\"text\":\"stop\"}"));
        Assert.Equal(("", 0), WakeWords.Parse("{\"text\":\"\"}"));

        Assert.Equal("Bonjour tout le monde", WakeWords.RemoveCommandWords("Bonjour tout le monde, stop.", ["stop"]));
        Assert.Equal("Arrêt", WakeWords.RemoveCommandWords("Arrêt Stop", ["stop"]));
        Assert.Equal("Un stop ici", WakeWords.RemoveCommandWords("Un stop ici", ["stop"]));
        Assert.Equal("Corrige le test.", WakeWords.RemoveCommandWords("Corrige le test. Hector, envoi.", ["hector", "envoie"]));
        Assert.Equal("Envoie le mail", WakeWords.RemoveCommandWords("Envoie le mail", ["hector", "envoie"]));
        Assert.True(WakeWords.EndsWith("[unk] hector envoie", ["hector", "envoie"]));
        Assert.False(WakeWords.EndsWith("envoie", ["hector", "envoie"]));
    }

    [Fact]
    public void Keyword_starts_the_dictation_which_stops_after_a_silence()
    {
        _controller.OnResult("hector", 0.9);
        Assert.Equal(["front", "start"], _actions);
        Assert.True(_controller.IsDictating);

        _dictation.OnScreen(Screen("", listening: true));
        _controller.OnVoice(true);
        _dictation.OnScreen(Screen("Bonjour", listening: true));
        _clock.Advance(WakeWordController.SilenceLimit);
        Assert.Equal(DictationState.Recording, _dictation.State);
        _controller.OnVoice(false);
        _clock.Advance(WakeWordController.SilenceLimit);
        Assert.Equal(DictationState.Waiting, _dictation.State);
        FinishDictation("Bonjour.");
        Assert.Equal("Bonjour.", _draft);
        Assert.False(_controller.IsDictating);
        Assert.Equal(["front", "start"], _actions);
    }

    [Fact]
    public void Keyword_then_send_sends_at_any_time_after_the_dictation_text()
    {
        _voiceSend = true;
        // Hors dictée : envoi immédiat. "envoie" seul ne fait rien.
        _controller.OnResult("envoie", 0.9);
        Assert.Empty(_actions);
        _controller.OnResult("hector envoie", 0.9);
        Assert.Equal(["send"], _actions);

        // Pendant une dictée du mot clé : arrêt, puis envoi une fois le texte arrivé, sans les mots de la commande.
        _actions.Clear();
        _controller.OnResult("hector", 0.9);
        _dictation.OnScreen(Screen("", listening: true));
        _controller.OnVoice(true);
        _controller.OnResult("[unk] [unk] hector envoie", 0.9);
        Assert.Equal(DictationState.Waiting, _dictation.State);
        Assert.Equal(["front", "start"], _actions);
        FinishDictation("Lance les tests. Hector, envoie.");
        Assert.Equal("Lance les tests.", _draft);
        Assert.Equal(["front", "start", "send"], _actions);

        // Pendant une dictée démarrée à la main : même chose.
        _actions.Clear();
        _draft = "";
        _dictation.Start(0);
        _dictation.OnScreen(Screen("", listening: true));
        _controller.OnResult("hector envoie", 0.9);
        Assert.Equal(DictationState.Waiting, _dictation.State);
        FinishDictation("Oui Hector envoie");
        Assert.Equal("Oui", _draft);
        Assert.Equal(["send"], _actions);
    }

    [Fact]
    public void Stop_word_ends_the_dictation_and_is_removed_from_the_input()
    {
        _controller.OnResult("hector", 0.9);
        _dictation.OnScreen(Screen("", listening: true));
        _controller.OnVoice(true);
        _controller.OnResult("[unk] [unk] stop", 0.9);
        Assert.Equal(DictationState.Waiting, _dictation.State);
        FinishDictation("Corrige le test. Stop.");
        Assert.Equal("Corrige le test.", _draft);

        // Envoi à la voix non coché : "hector envoie" ne fait rien.
        _controller.OnResult("hector envoie", 0.9);
        Assert.DoesNotContain("send", _actions);
    }

    [Fact]
    public void Dictation_stops_when_nobody_speaks_after_the_start_sound()
    {
        _controller.OnResult("hector", 0.9);
        _dictation.OnScreen(Screen("", listening: true));
        _clock.Advance(WakeWordController.FirstWordLimit);
        Assert.Equal(DictationState.Waiting, _dictation.State);
    }

    [Fact]
    public void No_wake_while_speaking_dictating_microphone_busy_without_session_or_below_confidence()
    {
        IsSpeaking = true;
        _controller.OnResult("hector", 0.9);
        IsSpeaking = false;
        MicrophoneBusy = true;
        _controller.OnResult("hector", 0.9);
        MicrophoneBusy = false;
        _controller.OnResult("hector", 0.5);
        _controller.OnResult("[unk] hector [unk]", 0.9);
        Dictation = null;
        _controller.OnResult("hector", 0.9);
        Dictation = _dictation;
        _dictation.Start(0);
        _controller.OnResult("hector", 0.9);
        Assert.Empty(_actions);
        _dictation.Cancel();

        _dictation.Refresh(false);
        _controller.OnResult("hector", 0.9);
        Assert.Equal(["failed"], _actions);
    }

    [Fact]
    public void Keyword_relaunches_a_stopped_session_then_dictates_once_it_is_ready()
    {
        _dictation.Refresh(false);
        var launched = new ClaudeDictation(_console, _clock, () => _draft, text => _draft = text);
        _relaunched = launched;
        _controller.OnResult("hector", 0.9);
        Assert.Equal(["relaunch", "front"], _actions);

        // Mot clé redit pendant le démarrage : rien de plus.
        _controller.OnResult("hector", 0.9);
        launched.Refresh(true);
        Assert.Equal(["relaunch", "front", "front", "start"], _actions);
        Assert.Equal(DictationState.Recording, launched.State);
        Assert.True(_controller.IsDictating);

        // Session jamais prête : abandon au bout de l'attente, avec le son d'échec.
        launched.Cancel();
        _controller.Dispose();
        _actions.Clear();
        launched.Refresh(false);
        _relaunched = new ClaudeDictation(_console, _clock, () => _draft, text => _draft = text);
        Dictation = launched;
        _controller.OnResult("hector", 0.9);
        _clock.Advance(WakeWordController.LaunchLimit);
        _relaunched.Refresh(true);
        Assert.Equal(["relaunch", "front", "failed"], _actions);
        Assert.Equal(DictationState.Idle, _relaunched.State);
    }

    /// <summary>Bloc de 100 ms d'une sinusoïde de l'amplitude donnée, en PCM 16 bits.</summary>
    private static byte[] Tone(double amplitude)
    {
        var block = new byte[3200];
        for (var index = 0; index < 1600; index++)
        {
            var sample = (short)(amplitude * Math.Sin(index * 0.3));
            block[2 * index] = (byte)sample;
            block[2 * index + 1] = (byte)(sample >> 8);
        }
        return block;
    }

    [Fact]
    public void Voice_activity_follows_the_level_above_the_background_noise()
    {
        var activity = new VoiceActivity();
        Assert.Equal(0, VoiceActivity.Level(new byte[3200]));
        Assert.InRange(VoiceActivity.Level(Tone(1000)), 690, 730);
        for (var block = 0; block < 50; block++)
            Assert.False(activity.Update(Tone(150)));
        Assert.True(activity.Update(Tone(3000)));
        Assert.True(activity.Speaking);
        Assert.False(activity.Update(Tone(2500)));
        Assert.True(activity.Update(Tone(150)));
        Assert.False(activity.Speaking);

        // Bruit de fond fort (ventilateur) : le seuil monte, la même voix n'est plus prise pour de la parole qu'au-dessus.
        for (var block = 0; block < 300; block++)
            activity.Update(Tone(1200));
        Assert.False(activity.Speaking);
        Assert.False(activity.Update(Tone(2000)));
        Assert.True(activity.Update(Tone(6000)));
    }

    [Fact]
    public void Keyword_opens_then_ends_the_conversation_of_an_agent_that_talks()
    {
        var voice = new ChatConversationTests.FakeConversation();
        Conversation = new ChatConversation(voice, "Codex");
        Conversation.Refresh(true);

        _controller.OnResult("hector", 1);
        Assert.True(voice.IsActive);
        Assert.False(_dictation.IsActive);
        Assert.Equal(["front"], _actions);

        // Micro tenu par la conversation elle-même : le mot clé la referme quand même.
        voice.Listen();
        MicrophoneBusy = true;
        _controller.OnResult("hector", 1);
        Assert.False(voice.IsActive);
        Assert.False(_dictation.IsActive);
    }

    [Fact]
    public void Keyword_opens_then_ends_the_supervisor_instead_of_the_dictation()
    {
        var supervisor = new FakeSupervisor();
        Supervisor = supervisor;
        _controller.OnResult("hector", 1);
        Assert.True(supervisor.IsActive);
        Assert.False(_dictation.IsActive);
        // Micro tenu par le superviseur lui-même : le mot clé le referme quand même.
        MicrophoneBusy = true;
        _controller.OnResult("hector", 1);
        Assert.False(supervisor.IsActive);
        Assert.Empty(_actions);
    }

    [Fact]
    public void Keyword_starts_the_dictation_when_the_supervisor_is_unavailable()
    {
        var supervisor = new FakeSupervisor { IsAvailable = false };
        Supervisor = supervisor;
        _controller.OnResult("hector", 1);
        Assert.False(supervisor.IsActive);
        Assert.Contains("start", _actions);
    }

    [Fact]
    public void Send_command_does_not_open_the_supervisor()
    {
        _voiceSend = true;
        _draft = "Continue";
        var supervisor = new FakeSupervisor();
        Supervisor = supervisor;
        _controller.OnResult("hector envoie", 1);
        Assert.False(supervisor.IsActive);
        Assert.Contains("send", _actions);
    }
}
