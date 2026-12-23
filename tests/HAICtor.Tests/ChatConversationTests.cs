using HAICtor.Core.Chat;
using HAICtor.Core.Providers;

namespace HAICtor.Tests;

public sealed class ChatConversationTests
{
    internal sealed class FakeConversation : IVoiceConversation
    {
        public bool IsActive { get; private set; }

        public bool IsListening { get; private set; }

        public event EventHandler? Changed;

        public event Action<string>? Failed;

        public event Action<string>? Heard;

        public void Hear(string text) => Heard?.Invoke(text);

        public Task StartAsync() => Set(true, false);

        public Task StopAsync() => Set(false, false);

        public void Listen() => Set(true, true);

        public void Fail(string error)
        {
            Set(false, false);
            Failed?.Invoke(error);
        }

        private Task Set(bool active, bool listening)
        {
            (IsActive, IsListening) = (active, listening);
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private readonly FakeConversation _voice = new();
    private readonly ChatViewModel _chat;
    private readonly List<DictationCue> _cues = [];

    public ChatConversationTests()
    {
        _chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), transcriber: new AgentDictationTests.FakeTranscriber(),
            agentName: "Codex", conversation: _voice);
        _chat.Conversation!.Cue += _cues.Add;
    }

    [Fact]
    public void Conversation_and_dictation_share_the_microphone()
    {
        var conversation = _chat.Conversation!;
        Assert.False(conversation.IsAvailable);
        conversation.Toggle();
        Assert.Equal(ConversationState.Idle, conversation.State);

        _chat.Ready();
        Assert.True(conversation.IsAvailable);
        conversation.Toggle();
        Assert.Equal(ConversationState.Opening, conversation.State);
        Assert.False(_chat.Dictation.IsAvailable);
        Assert.Empty(_cues);

        _voice.Listen();
        Assert.Equal([DictationCue.Started], _cues);
        conversation.Toggle();
        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Equal([DictationCue.Started, DictationCue.Stopped], _cues);

        Assert.True(_chat.Dictation.IsAvailable);
        _chat.Dictation.Start(0);
        Assert.False(conversation.IsAvailable);
        Assert.Equal(DictationState.Recording, _chat.Dictation.State);
    }

    [Fact]
    public void Failure_is_shown_until_the_next_start()
    {
        _chat.Ready();
        _chat.Conversation!.Toggle();
        _voice.Fail("no network");
        Assert.Equal("The conversation with Codex stopped: no network", _chat.Conversation.Message);
        Assert.Equal([DictationCue.Failed], _cues);
        _chat.Conversation.Toggle();
        Assert.Null(_chat.Conversation.Message);
    }
}
