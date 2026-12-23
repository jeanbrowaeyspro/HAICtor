using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using static HAICtor.Core.ClaudeCode.ClaudeCodeFormat;

namespace HAICtor.Tests;

/// <summary>Dictée reprise dans la saisie : touche répétée, texte en direct, texte final, vidage, échecs.</summary>
public sealed class ChatDictationTests
{
    private readonly RecordingConsole _console = new();
    private readonly ChatViewModelTests.TestClock _clock = new(DateTimeOffset.UnixEpoch);
    private readonly ChatDictation _dictation;
    private string _draft = "Avant après";
    private int? _caret;
    private readonly List<DictationCue> _cues = [];

    public ChatDictationTests()
    {
        _dictation = new ClaudeDictation(_console, _clock, () => _draft, text => _draft = text);
        _dictation.Finished += caret => _caret = caret;
        _dictation.Cue += _cues.Add;
        _dictation.Refresh(true);
    }

    private static TerminalScreen Screen(string text, bool listening = false, int level = -1, bool noSpeech = false) =>
        new(InputBox: true) { Dictation = text.Length == 0 && !listening && !noSpeech ? null : new DictationScreen(text, listening, level, noSpeech) };

    private int Count(string keys) => _console.Sent.Count(sent => sent == (keys, false));

    [Fact]
    public void Shows_text_live_then_clears_Claude_Code_input()
    {
        _dictation.Start(6);
        _clock.Advance(ClaudeDictation.RepeatInterval);
        Assert.Equal((DictationState.Recording, 2), (_dictation.State, Count(Voice.HoldKey)));
        _dictation.OnScreen(Screen("", listening: true, level: 2));
        _dictation.OnScreen(Screen("Bonjour", listening: true, level: 3));
        Assert.Equal(("Avant Bonjour après", 3), (_draft, _dictation.Level));
        Assert.Equal([DictationCue.Started], _cues);

        _dictation.Stop();
        Assert.Equal([DictationCue.Started, DictationCue.Stopped], _cues);
        _clock.Advance(ClaudeDictation.RepeatInterval);
        Assert.Equal((DictationState.Waiting, 2, -1), (_dictation.State, Count(Voice.HoldKey), _dictation.Level));
        _dictation.OnScreen(Screen("Bonjour tout", listening: true, level: 1));
        Assert.Equal(0, Count(Voice.ClearLine));
        _dictation.OnScreen(Screen("Bonjour, tout le monde."));
        Assert.Equal(("Avant Bonjour, tout le monde. après", 1), (_draft, Count(Voice.ClearLine)));
        _dictation.OnScreen(Screen("Bonjour,"));
        Assert.Equal((DictationState.Waiting, 2), (_dictation.State, Count(Voice.ClearLine)));
        _dictation.OnScreen(Screen(""));
        Assert.Equal((DictationState.Idle, "Avant Bonjour, tout le monde.".Length), (_dictation.State, _caret));
        Assert.Equal(2, _cues.Count);
    }

    [Fact]
    public void Removes_the_passage_without_speech_or_final_text()
    {
        _dictation.Start(_draft.Length);
        _dictation.OnScreen(Screen("", listening: true, level: 0));
        _dictation.OnScreen(Screen("", noSpeech: true));
        Assert.Equal((DictationState.Idle, "Avant après", 1, null), (_dictation.State, _draft, Count(Voice.ClearLine), _dictation.Message));

        _dictation.Start(0);
        _dictation.OnScreen(Screen("Mot", listening: true, level: 4));
        Assert.Equal("Mot Avant après", _draft);
        _dictation.Stop();
        _clock.Advance(ChatDictation.FinalTimeout);
        Assert.Equal(("Avant après", DictationState.Waiting), (_draft, _dictation.State));
        Assert.NotNull(_dictation.Message);
        _clock.Advance(ClaudeDictation.ClearTimeout);
        Assert.Equal(DictationState.Idle, _dictation.State);
        // Fin d'écoute signalée aussi quand elle s'arrête seule, sans parole.
        Assert.Equal([DictationCue.Started, DictationCue.Stopped, DictationCue.Started, DictationCue.Stopped], _cues);
    }

    [Fact]
    public void Stops_or_refuses_when_Claude_Code_cannot_dictate()
    {
        _dictation.Start(0);
        _dictation.Stop();
        _clock.Advance(ClaudeDictation.StartGrace);
        Assert.Equal((DictationState.Idle, "Avant après"), (_dictation.State, _draft));
        Assert.NotNull(_dictation.Message);
        Assert.Equal([DictationCue.Failed], _cues);

        _dictation.Start(0);
        Assert.Null(_dictation.Message);
        _dictation.Refresh(false);
        Assert.Equal((DictationState.Waiting, false), (_dictation.State, _dictation.IsAvailable));
        _dictation.Cancel();

        _dictation.Refresh(true);
        _dictation.AccountAllows = false;
        _dictation.Start(0);
        Assert.Equal((DictationState.Idle, false, true), (_dictation.State, _dictation.IsAvailable, _dictation.NeedsClaudeAiAccount));
    }
}
