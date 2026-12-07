using HAICtor.Core.Chat;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;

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

        await new TurnSummarizer(claude, () => "haiku").SummarizeAsync(Guid.NewGuid(), Source, WaitReason.Finished, summaries.Add);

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
        await new TurnSummarizer(none, () => "").SummarizeAsync(Guid.NewGuid(), Source, WaitReason.Finished, summaries.Add);
        Assert.Empty(none.Requests);

        await new TurnSummarizer(new FakeBackgroundClaude(), () => "haiku").SummarizeAsync(Guid.NewGuid(), Source, WaitReason.Finished, summaries.Add);
        var unreadable = new FakeBackgroundClaude((_, _) => Task.FromResult(new BackgroundClaudeResult(0, "DONE: seulement ça", "")));
        await new TurnSummarizer(unreadable, () => "haiku").SummarizeAsync(Guid.NewGuid(), Source, WaitReason.Finished, summaries.Add);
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

        var previous = summarizer.SummarizeAsync(id, Source, WaitReason.Finished, summaries.Add);
        await summarizer.SummarizeAsync(id, Source, WaitReason.Finished, summaries.Add);
        first.SetResult(new BackgroundClaudeResult(0, "DONE: un\nLEFT: tout", ""));
        await previous;

        Assert.Equal([new TurnSummary("deux", "rien")], summaries);
    }

    [Fact]
    public async Task A_wait_asks_for_the_sentence_to_say_the_risk_and_the_suggestion()
    {
        var claude = new FakeBackgroundClaude((_, _) => Task.FromResult(new BackgroundClaudeResult(0,
            "DONE: Build nettoyé.\nLEFT: autorisation\nSAY: \"veut supprimer le dossier build\"\nRISK: **delete**\n", "")));
        var summaries = new List<TurnSummary>();
        await new TurnSummarizer(claude, () => "haiku", () => true, () => true).SummarizeAsync(Guid.NewGuid(), Source, WaitReason.Permission, summaries.Add);

        var summary = Assert.Single(summaries);
        Assert.Equal(("veut supprimer le dossier build", PermissionRisk.Delete, (string?)null), (summary.Say, summary.Risk, summary.Suggestion));
        var prompt = claude.Requests[0].Input;
        Assert.Contains("SAY:", prompt);
        Assert.Contains("RISK:", prompt);
        Assert.DoesNotContain("SUGGEST:", prompt);
    }

    [Fact]
    public void Prompt_depends_on_the_wait_and_the_settings()
    {
        Assert.DoesNotContain("SAY:", TurnSummarizer.PromptFor(WaitReason.Finished, true, true));
        Assert.DoesNotContain("RISK:", TurnSummarizer.PromptFor(WaitReason.Permission, false, true));
        Assert.Contains("SUGGEST:", TurnSummarizer.PromptFor(WaitReason.Question, false, true));
        Assert.DoesNotContain("SUGGEST:", TurnSummarizer.PromptFor(WaitReason.Question, true, false));
        Assert.Contains(Localizer.Instance.IsFrench ? "in French" : "in English", TurnSummarizer.PromptFor(WaitReason.Question, false, false));
    }

    [Fact]
    public void Optional_lines_are_read_and_unknown_risk_is_ignored()
    {
        var summary = TurnSummarizer.Parse("DONE: a\nLEFT: b\nSUGGEST: PostgreSQL\nRISK: peut-être");
        Assert.Equal(("PostgreSQL", (PermissionRisk?)null, (string?)null), (summary!.Suggestion, summary.Risk, summary.Say));
        Assert.Equal(new TurnSummary("a", "b"), summary.WithoutWaitDetails());
        // La phrase dite n'est pas gardée dans sessions.json.
        var json = System.Text.Json.JsonSerializer.Serialize(summary with { Say = "x" }, HAICtor.Core.Storage.JsonFile.Options);
        Assert.DoesNotContain("say", json);
        Assert.Contains("PostgreSQL", json);
    }
}
