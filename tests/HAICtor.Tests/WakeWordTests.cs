using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Speech;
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
        _dictation = new ChatDictation(_console, _clock, () => _draft, text => _draft = text);
        _dictation.Refresh(true);
        Dictation = _dictation;
        _controller = new WakeWordController(this, _clock, () => "HAICtor", () => 50, () => _voiceSend, french: true);
    }

    public bool IsSpeaking { get; set; }

    public bool MicrophoneBusy { get; set; }

    public ChatDictation? Dictation { get; set; }

    void IWakeWordHost.BringToFront() => _actions.Add("front");

    void IWakeWordHost.StartDictation()
    {
        _actions.Add("start");
        _dictation.Start(_draft.Length);
    }

    void IWakeWordHost.RemoveCommandWord(string word) => _draft = WakeWords.RemoveCommandWord(_draft, word);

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
        Assert.Equal("[\"hector\", \"stop\", \"envoie\", \"[unk]\"]", WakeWords.Grammar("HAICtor", french: true));
        Assert.Equal("[\"ok ordi\", \"stop\", \"send\", \"[unk]\"]", WakeWords.Grammar("OK, Ordi !", french: false));
        Assert.Equal(["zebre"], WakeWords.Missing("Zèbre", new HashSet<string> { "hector" }));
        Assert.Equal(0.9, WakeWords.MinimumConfidence(0), 3);
        Assert.Equal(0.4, WakeWords.MinimumConfidence(100), 3);

        Assert.Equal(("hector", 0.8), WakeWords.Parse("{\"result\":[{\"conf\":0.8,\"word\":\"hector\"}],\"text\":\"hector\"}"));
        Assert.Equal(("[unk] stop", 0.95), WakeWords.Parse("{\"result\":[{\"conf\":0.3,\"word\":\"[unk]\"},{\"conf\":0.95,\"word\":\"stop\"}],\"text\":\"stop\"}"));
        Assert.Equal(("", 0), WakeWords.Parse("{\"text\":\"\"}"));

        Assert.Equal("Bonjour tout le monde", WakeWords.RemoveCommandWord("Bonjour tout le monde, stop.", "stop"));
        Assert.Equal("Arrêt", WakeWords.RemoveCommandWord("Arrêt Stop", "stop"));
        Assert.Equal("Un stop ici", WakeWords.RemoveCommandWord("Un stop ici", "stop"));
    }

    [Fact]
    public void Keyword_starts_the_dictation_which_stops_after_a_silence_then_send_by_voice()
    {
        _voiceSend = true;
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

        _controller.OnResult("[unk] envoie", 0.9);
        Assert.Equal(["front", "start", "send"], _actions);
        _controller.OnResult("envoie", 0.9);
        Assert.Single(_actions, "send");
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

        // Envoi à la voix non coché : "envoie" ne fait rien.
        _controller.OnResult("envoie", 0.9);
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
}
