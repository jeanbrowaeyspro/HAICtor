using HAICtor.Core.Chat;
using HAICtor.Core.Compaction;
using HAICtor.Core.Model;

namespace HAICtor.Tests;

/// <summary>Résumé "Fait / Reste" de fin de tour : appel du Claude Code invisible, lecture de la réponse, réglage "Aucun".</summary>
public sealed class TurnSummarizerTests
{
    private static readonly CompactionSource Source = new("t.jsonl", Guid.NewGuid(), @"C:\Outil", new Dictionary<string, string>());

    [Fact]
    public async Task Summary_runs_on_a_throwaway_copy_with_the_chosen_model()
    {
        var claude = new FakeBackgroundClaude((_, _) => Task.FromResult(new BackgroundClaudeResult(0, "**DONE:** Axes réglés.\n- LEFT: valider la course\n", "")));
        var summaries = new List<TurnSummary>();

        await new TurnSummarizer(claude, () => "haiku").SummarizeAsync(Guid.NewGuid(), Source, summaries.Add);

        Assert.Equal([new TurnSummary("Axes réglés.", "valider la course")], summaries);
        var arguments = Assert.Single(claude.Requests).Arguments;
        Assert.Equal(Source.SessionId.ToString("D"), FakeBackgroundClaude.CopyId(claude.Requests[0]));
        Assert.Contains("--fork-session", arguments);
        Assert.Contains("--no-session-persistence", arguments);
        Assert.Equal("haiku", arguments[^1]);
    }

    [Fact]
    public async Task No_model_failure_or_unreadable_answer_give_no_summary()
    {
        var summaries = new List<TurnSummary>();
        var none = new FakeBackgroundClaude();
        await new TurnSummarizer(none, () => "").SummarizeAsync(Guid.NewGuid(), Source, summaries.Add);
        Assert.Empty(none.Requests);

        await new TurnSummarizer(new FakeBackgroundClaude(), () => "haiku").SummarizeAsync(Guid.NewGuid(), Source, summaries.Add);
        var unreadable = new FakeBackgroundClaude((_, _) => Task.FromResult(new BackgroundClaudeResult(0, "DONE: seulement ça", "")));
        await new TurnSummarizer(unreadable, () => "haiku").SummarizeAsync(Guid.NewGuid(), Source, summaries.Add);
        Assert.Empty(summaries);
        Assert.DoesNotContain(TurnSummarizer.ModelChoices, choice => choice.Label == "Default model");
        Assert.Equal("", TurnSummarizer.ModelChoices[0].Value);
    }

    [Fact]
    public async Task A_new_turn_drops_the_previous_summary()
    {
        var first = new TaskCompletionSource<BackgroundClaudeResult>();
        var calls = 0;
        var claude = new FakeBackgroundClaude((_, token) => ++calls == 1
            ? first.Task.WaitAsync(token)
            : Task.FromResult(new BackgroundClaudeResult(0, "DONE: deux\nLEFT: rien", "")));
        var summarizer = new TurnSummarizer(claude, () => "haiku");
        var summaries = new List<TurnSummary>();
        var id = Guid.NewGuid();

        var previous = summarizer.SummarizeAsync(id, Source, summaries.Add);
        await summarizer.SummarizeAsync(id, Source, summaries.Add);
        first.SetResult(new BackgroundClaudeResult(0, "DONE: un\nLEFT: tout", ""));
        await previous;

        Assert.Equal([new TurnSummary("deux", "rien")], summaries);
    }
}
