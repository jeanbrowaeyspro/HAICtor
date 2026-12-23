using HAICtor.Core.Chat;

namespace HAICtor.Tests;

/// <summary>Dictée de Vibe : morceaux de texte en direct, fin, échec au démarrage.</summary>
public sealed class AgentDictationTests
{
    private readonly FakeTranscriber _transcriber = new();
    private readonly AgentDictation _dictation;
    private string _draft = "Avant après";
    private int? _caret;
    private readonly List<DictationCue> _cues = [];

    public AgentDictationTests()
    {
        _dictation = new AgentDictation("Codex", _transcriber, new ChatViewModelTests.TestClock(DateTimeOffset.UnixEpoch),
            () => _draft, text => _draft = text);
        _dictation.Finished += caret => _caret = caret;
        _dictation.Cue += _cues.Add;
        _dictation.Refresh(true);
    }

    [Fact]
    public void Shows_the_deltas_live_until_the_stop_is_answered()
    {
        _dictation.Start(6);
        _transcriber.Delta("Bonjour");
        _transcriber.Delta(" à tous.");
        Assert.Equal(("Avant Bonjour à tous. après", DictationState.Recording), (_draft, _dictation.State));
        _dictation.Stop();
        Assert.Equal((DictationState.Idle, "Avant Bonjour à tous.".Length), (_dictation.State, _caret));
        Assert.Equal([DictationCue.Started, DictationCue.Stopped], _cues);
        _transcriber.Delta("tard");
        Assert.Equal("Avant Bonjour à tous. après", _draft);
    }

    [Fact]
    public void Reports_a_refused_start()
    {
        _transcriber.StartError = "No microphone";
        _dictation.Start(0);
        Assert.Equal((DictationState.Idle, "Avant après"), (_dictation.State, _draft));
        Assert.Contains("No microphone", _dictation.Message);
        Assert.Equal([DictationCue.Failed], _cues);
    }

    internal sealed class FakeTranscriber : IVoiceTranscriber
    {
        public string? StartError;
        public event Action<string>? TranscriptionDelta;
        public event Action<string>? TranscriptionFailed { add { } remove { } }
        public void Delta(string text) => TranscriptionDelta?.Invoke(text);
        public Task<string?> StartTranscriptionAsync() => Task.FromResult(StartError);
        public Task<string?> StopTranscriptionAsync() => Task.FromResult<string?>(null);
        public Task CancelTranscriptionAsync() => Task.CompletedTask;
    }
}
