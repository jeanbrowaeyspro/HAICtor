using System.Collections.ObjectModel;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;

namespace HAICtor.Tests;

/// <summary>Recherche dans le fil (Ctrl+F) : occurrences, options, compteur, navigation et dépliage.</summary>
public sealed class ChatSearchTests
{
    private static readonly DateTimeOffset Time = DateTimeOffset.Now;

    [Theory]
    [InlineData("Le Défaut et le défaut", "défaut", false, false, false, new[] { 3, 16 })]
    [InlineData("Le Défaut et le défaut", "défaut", true, false, false, new[] { 16 })]
    [InlineData("Le Défaut et le defaut", "defaut", false, false, true, new[] { 3, 16 })]
    [InlineData("Le Défaut et le defaut", "defaut", false, false, false, new[] { 16 })]
    [InlineData("axe axes taxe axe_1 axe", "axe", false, true, false, new[] { 0, 20 })]
    [InlineData("aaaa", "aa", false, false, false, new[] { 0, 2 })]
    [InlineData("élan Élan", "ELAN", false, true, true, new[] { 0, 5 })]
    public void Find_respects_case_whole_word_and_accents(string text, string query, bool matchCase, bool wholeWord,
        bool ignoreAccents, int[] expected) =>
        Assert.Equal(expected, TextFinder.Find(text, query, new TextSearchOptions(matchCase, wholeWord, ignoreAccents)));

    [Fact]
    public void Plain_text_of_markdown_keeps_displayed_text_only()
    {
        var plain = ChatSearchText.Plain("# Titre\n\nUn **mot** et un [lien](https://a.b) `code`\n\n- un\n- deux\n\n```cs\nvar x;\n```\n\n| A | B |\n|---|---|\n| 1 | 2 |");
        Assert.Equal("Titre\nUn mot et un lien code\nun\ndeux\nvar x;\nA\nB\n1\n2\n", plain);
    }

    [Fact]
    public void Search_counts_navigates_wraps_and_expands()
    {
        var longPrompt = new ChatPromptItem(Time, string.Join("\n", Enumerable.Range(1, 30).Select(i => $"ligne {i}")) + "\nvanne");
        var steps = new ChatStepsItem(Time, expanded: false);
        steps.Entries.Add(new ChatStepItem(new ChatToolItem(Time, "Read", "", "{}", "t1"), "Lecture", "vanne.st"));
        var items = new ObservableCollection<ChatItem>
        {
            new ChatPromptItem(Time, "Ouvre la vanne"),
            new ChatReplyItem(Time, "La **vanne** est ouverte."),
            longPrompt,
            steps,
        };
        var search = new ChatSearch(items);
        var navigated = new List<ChatSearchMatch>();
        search.Navigated += (_, match) => navigated.Add(match);

        search.Query = "vanne";
        Assert.Empty(search.Matches);
        Assert.Empty(navigated);

        search.Open();
        Assert.Equal(4, search.Matches.Count);
        Assert.Equal("1 / 4", search.Counter);
        Assert.Same(items[0], navigated[^1].Root);

        search.NextCommand.Execute(null);
        search.NextCommand.Execute(null);
        Assert.Same(longPrompt, search.Current!.Root);
        Assert.True(longPrompt.IsExpanded);
        search.NextCommand.Execute(null);
        Assert.True(steps.IsExpanded);
        Assert.IsType<ChatStepItem>(search.Current!.Source);
        search.NextCommand.Execute(null);
        Assert.Equal("1 / 4", search.Counter);
        search.PreviousCommand.Execute(null);
        Assert.Equal("4 / 4", search.Counter);

        // Nouveau message : compté, l'occurrence courante reste la même.
        items.Add(new ChatReplyItem(Time, "Vanne fermée."));
        Assert.Equal("4 / 5", search.Counter);
        steps.Entries.Add(new ChatStepItem(new ChatToolItem(Time, "Read", "", "{}", "t2"), "Lecture", "vanne2.st"));
        Assert.Equal(6, search.Matches.Count);

        search.MatchCase = true;
        Assert.Equal(5, search.Matches.Count);
        search.Query = "robinet";
        Assert.Equal(Localizer.Instance["No results"], search.Counter);
        Assert.True(search.HasNoResults);

        search.Close();
        Assert.Empty(search.Matches);
        Assert.Equal("robinet", search.Query);
        items.Add(new ChatReplyItem(Time, "robinet"));
        Assert.Empty(search.Matches);
    }

    [Fact]
    public void New_search_starts_at_the_first_visible_item()
    {
        var items = new ObservableCollection<ChatItem>
        {
            new ChatReplyItem(Time, "axe 1"),
            new ChatReplyItem(Time, "axe 2"),
            new ChatReplyItem(Time, "axe 3"),
        };
        var search = new ChatSearch(items) { StartItem = items[1] };
        search.Open();
        search.Query = "axe";
        Assert.Same(items[1], search.Current!.Root);
    }
}
