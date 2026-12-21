using HAICtor.Core.Chat;
using HAICtor.Core.Providers.Vibe;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

public sealed class VibePromptSuggestionTests
{
    private static TranscriptEntry Entry(TranscriptEntryKind kind, string text) => new(kind, DateTimeOffset.UnixEpoch, null, text);

    [Fact]
    public void Request_uses_the_user_messages_and_only_the_last_reply()
    {
        var request = VibePromptSuggestion.Request(
        [
            Entry(TranscriptEntryKind.Prompt, "Première demande"),
            Entry(TranscriptEntryKind.Text, "Première réponse"),
            Entry(TranscriptEntryKind.Prompt, "Dernière demande"),
            Entry(TranscriptEntryKind.Text, "Dernière réponse"),
        ]);

        Assert.NotNull(request);
        Assert.Contains("Première demande", request);
        Assert.Contains("Dernière demande", request);
        Assert.Contains("<agent_last_reply>\nDernière réponse\n</agent_last_reply>", request);
        Assert.DoesNotContain("Première réponse", request);
    }

    [Fact]
    public void Request_requires_a_final_reply()
    {
        Assert.Null(VibePromptSuggestion.Request([Entry(TranscriptEntryKind.Prompt, "Question")]));
        Assert.Null(VibePromptSuggestion.Request([]));
    }

    [Theory]
    [InlineData("Lance les tests", "Lance les tests")]
    [InlineData("\"Lance les tests\"", "Lance les tests")]
    [InlineData("NONE", null)]
    [InlineData("une\ndeux", null)]
    [InlineData("", null)]
    public void Clean_accepts_only_a_short_single_line_message(string? reply, string? expected) =>
        Assert.Equal(expected, VibePromptSuggestion.Clean(reply));

    [Fact]
    public void Clean_rejects_too_many_words() =>
        Assert.Null(VibePromptSuggestion.Clean("un deux trois quatre cinq six sept huit neuf dix onze douze treize"));

    [Fact]
    public void Computed_suggestion_uses_the_existing_acceptance_path()
    {
        using var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
        chat.SetSuggestion("Lance les tests");

        Assert.True(chat.HasSuggestion);
        Assert.True(chat.AcceptSuggestion());
        Assert.Equal("Lance les tests", chat.Draft);
    }
}
