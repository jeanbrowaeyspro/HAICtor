using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Relay;
using HAICtor.Core.Updates;

namespace HAICtor.Tests;

/// <summary>
/// Saisie en cours qui retient une mise à jour (texte non envoyé modifié depuis moins d'une minute, dictée), bandeau
/// d'attente, texte non envoyé remis après le redémarrage.
/// </summary>
public class TypingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 9, 0, 0, TimeSpan.FromHours(1));

    private static readonly HookSnapshot Asking = new(SessionState.WaitingForInput, Start, false, Question: true);

    private readonly ChatViewModelTests.TestClock _clock = new(Start);
    private readonly ChatViewModel _chat;

    public TypingTests() => _chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), clock: _clock);

    private ChatQuestionItem AskQuestion()
    {
        _chat.ApplyRelay(Asking, [RelayPermission.FromHookInput(
            RelayInputs.Permission(QuestionTools.Ask, false, RelayInputs.Questions), "q1", Start, 1)!]);
        return Assert.IsType<ChatQuestionItem>(_chat.Items.Single());
    }

    [Fact]
    public void Unsent_text_counts_as_typing_until_one_minute_without_change()
    {
        Assert.False(_chat.IsTyping);
        _chat.Draft = "Bonjour";
        Assert.True(_chat.IsTyping);
        _clock.Advance(TimeSpan.FromSeconds(50));
        Assert.True(_chat.IsTyping);

        // Toute modification remet le délai à zéro.
        _chat.Draft = "Bonjour Claude";
        _clock.Advance(TimeSpan.FromSeconds(50));
        Assert.True(_chat.IsTyping);
        _clock.Advance(TimeSpan.FromSeconds(11));
        Assert.False(_chat.IsTyping);

        // Texte effacé : plus de saisie en cours, même tout de suite.
        _chat.Draft = "x";
        Assert.True(_chat.IsTyping);
        _chat.Draft = "";
        Assert.False(_chat.IsTyping);
    }

    [Fact]
    public void Dictation_counts_as_typing_whatever_the_time()
    {
        _chat.Dictation.Refresh(true);
        _chat.Dictation.Start(0);
        Assert.True(_chat.Dictation.IsActive);
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(_chat.IsTyping);
        _chat.Dictation.Cancel();
        Assert.False(_chat.IsTyping);
    }

    [Fact]
    public void Free_answer_of_a_question_counts_as_typing()
    {
        var question = AskQuestion().Questions.Single();
        Assert.Null(_chat.UnsentAnswer);
        question.OtherText = " Autre base ";
        Assert.Equal("Autre base", _chat.UnsentAnswer);
        Assert.True(_chat.IsTyping);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False(_chat.IsTyping);
        Assert.Equal("Autre base", _chat.UnsentAnswer);
    }

    [Fact]
    public void Restored_draft_is_put_back_without_counting_as_typing()
    {
        var replaced = 0;
        _chat.DraftReplaced += (_, _) => replaced++;
        _chat.RestoreUnsent("Texte d'avant", null);
        Assert.Equal("Texte d'avant", _chat.Draft);
        Assert.Equal(1, replaced);
        Assert.False(_chat.IsTyping);
    }

    [Fact]
    public void Restored_answer_goes_back_into_the_question_asked_again()
    {
        _chat.RestoreUnsent(null, "Autre base");
        Assert.Equal("", _chat.Draft);
        var question = AskQuestion().Questions.Single();
        Assert.Equal("Autre base", question.OtherText);
        Assert.False(_chat.IsTyping);
    }

    [Fact]
    public void Restored_answer_goes_into_the_input_when_the_turn_ends_without_the_question()
    {
        _chat.RestoreUnsent("Début", "Autre base");
        _chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Running, Start, false), null) { StartedAt = Start });
        Assert.Equal("Début", _chat.Draft);
        _chat.ApplyActivity(new SessionActivity(new HookSnapshot(SessionState.Finished, Start.AddSeconds(5), false), null) { StartedAt = Start });
        Assert.Equal("Début" + Environment.NewLine + "Autre base", _chat.Draft);
        Assert.False(_chat.IsTyping);
    }

    [Fact]
    public void Banner_tells_what_the_update_is_waiting_for()
    {
        var text = Localizer.Instance;
        Assert.True(new UpdateWait(0, false).IsFree);
        Assert.False(new UpdateWait(0, true).IsFree);
        Assert.False(new UpdateWait(2, false).IsFree);
        Assert.Equal(text.Format("The update to version {0} is waiting for {1} working session(s) to finish. HAICtor will then restart on its own.", "2.2.4", 2),
            new UpdateWait(2, false).BannerText("2.2.4"));
        Assert.Equal(text.Format("The update to version {0} is waiting for you to finish typing. HAICtor will restart on its own 1 min after your last keystroke if the message is not sent. Your text will be put back in the input box.", "2.2.4"),
            new UpdateWait(0, true).BannerText("2.2.4"));
        Assert.Equal(text.Format("The update to version {0} is waiting for {1} working session(s) to finish and for you to finish typing. Your text will be put back in the input box.", "2.2.4", 1),
            new UpdateWait(1, true).BannerText("2.2.4"));
        Assert.Contains("1 min", new UpdateWait(0, true).BannerText("2.2.4"));
    }
}
