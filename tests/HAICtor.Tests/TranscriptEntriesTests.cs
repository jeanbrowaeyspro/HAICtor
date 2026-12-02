using System.Text.Json;
using HAICtor.Core.Transcripts;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

public class TranscriptEntriesTests
{
    private static string UserLine(object content, bool compactSummary = false) => JsonSerializer.Serialize(new
    {
        type = "user",
        isCompactSummary = compactSummary,
        timestamp = "2026-11-13T08:00:00.000Z",
        message = new { role = "user", content },
    });

    [Fact]
    public void Parse_ReadsMessageAbsorbedMidTurn()
    {
        var entry = Assert.Single(TranscriptEntries.Parse(Queued("essaye de paralléliser"), mainConversation: true));
        Assert.Equal(TranscriptEntryKind.Prompt, entry.Kind);
        Assert.Equal("essaye de paralléliser", entry.Text);

        // Notification de fin d'une tâche de fond absorbée de la même façon : jamais affichée.
        Assert.Empty(TranscriptEntries.Parse(Queued("<task-notification>\n<task-id>a1</task-id>", origin: "task-notification")));
        Assert.Empty(TranscriptEntries.Parse(Queued("<task-notification>\n<task-id>a1</task-id>")));
    }

    [Fact]
    public void Parse_ReadsPromptTextAndTools()
    {
        Assert.Equal(TranscriptEntryKind.Prompt, Assert.Single(TranscriptEntries.Parse(Prompt("Bonjour", 2))).Kind);

        var entries = TranscriptEntries.Parse(Assistant("tool_use", 100, 3, blocks:
        [
            Thinking("réflexion"),
            TextBlock("Je lis."),
            ToolUse("t1", "Bash", new { command = "dir\nls", description = "Liste" }),
        ]));
        Assert.Equal([TranscriptEntryKind.Thinking, TranscriptEntryKind.Text, TranscriptEntryKind.ToolUse], entries.Select(e => e.Kind));
        Assert.Equal("réflexion", entries[0].Text);
        var tool = entries[2];
        Assert.Equal("Bash", tool.Title);
        Assert.Equal("t1", tool.ToolUseId);
        Assert.Equal("dir ...", tool.Summary);
        Assert.Equal("command: dir\nls\ndescription: Liste", tool.Text);
        Assert.Contains("\"command\"", tool.Input);
        Assert.Equal(Start.AddSeconds(3), tool.Time);

        var result = Assert.Single(TranscriptEntries.Parse(ToolResult("t1", isError: true, text: "échec")));
        Assert.Equal(TranscriptEntryKind.ToolError, result.Kind);
        Assert.Equal("t1", result.ToolUseId);
        Assert.Equal("échec", result.Text);
    }

    [Fact]
    public void Parse_SkipsSidechainMetaAndBrokenLines()
    {
        Assert.Empty(TranscriptEntries.Parse(Prompt("sous-agent", sidechain: true), mainConversation: true));
        Assert.Single(TranscriptEntries.Parse(Prompt("sous-agent", sidechain: true)));
        Assert.Empty(TranscriptEntries.Parse(MetaPrompt("rappel")));
        Assert.Empty(TranscriptEntries.Parse("{\"type\":\"user\",\"mess"));
        Assert.Empty(TranscriptEntries.Parse(Notification("a1", "completed", 4)));
        Assert.Empty(TranscriptEntries.Parse(UserLine("<task-notification><status>completed</status></task-notification>")));
    }

    [Fact]
    public void Parse_TurnsClaudeCodeLinesIntoNotices()
    {
        var command = Assert.Single(TranscriptEntries.Parse(UserLine(
            "<command-name>/model</command-name>\n<command-message>model</command-message>\n<command-args>opus</command-args>")));
        Assert.Equal((TranscriptEntryKind.Notice, TranscriptEntries.CommandNotice, "/model opus"), (command.Kind, command.Title, command.Text));

        var output = Assert.Single(TranscriptEntries.Parse(UserLine("<local-command-stdout>Modèle : Opus</local-command-stdout>")));
        Assert.Equal((TranscriptEntries.OutputNotice, "Modèle : Opus"), (output.Title, output.Text));

        Assert.Empty(TranscriptEntries.Parse(UserLine("<local-command-stdout></local-command-stdout>")));

        Assert.Empty(TranscriptEntries.Parse(UserLine("<command-name>/reload-plugins</command-name>\n<command-args></command-args>")));
        Assert.Empty(TranscriptEntries.Parse(UserLine("<command-name>/reload-skills</command-name>\n<command-args></command-args>")));
        foreach (var stdout in new[] { "Reloaded: 13 plugins · 52 skills", "Reloaded skills: 82 skills available (none added or removed)." })
        {
            var reloaded = Assert.Single(TranscriptEntries.Parse(UserLine($"<local-command-stdout>{stdout}</local-command-stdout>")));
            Assert.Equal((TranscriptEntryKind.Notice, TranscriptEntries.ReloadedNotice, ""), (reloaded.Kind, reloaded.Title, reloaded.Text));
            var system = JsonSerializer.Serialize(new
            {
                type = "system",
                subtype = "local_command",
                content = $"<local-command-stdout>{stdout}</local-command-stdout>",
                timestamp = "2026-11-19T10:26:51.259Z",
            });
            Assert.Equal(TranscriptEntries.ReloadedNotice, Assert.Single(TranscriptEntries.Parse(system)).Title);
        }
        Assert.Empty(TranscriptEntries.Parse(UserLine("<local-command-caveat>Caveat</local-command-caveat>")));

        var interrupted = Assert.Single(TranscriptEntries.Parse(UserLine(new[] { new { type = "text", text = "[Request interrupted by user]" } })));
        Assert.Equal(TranscriptEntries.InterruptedNotice, interrupted.Title);

        var compacted = Assert.Single(TranscriptEntries.Parse(UserLine("This session is being continued...", compactSummary: true)));
        Assert.Equal((TranscriptEntryKind.Summary, TranscriptEntries.CompactedNotice, "This session is being continued..."),
            (compacted.Kind, compacted.Title, compacted.Text));
    }

    /// <summary>Texte de reprise suivi du message qui a déclenché la bascule : le résumé, puis le message en bulle.</summary>
    [Theory]
    [InlineData("<pasted_content id=\"ab12\">\nThis conversation continues an earlier session. Summary of that session:\n\nRésumé\n\n" +
        "Take this context into account, then reply to my message below:\n\nEt la suite ?\n</pasted_content id=\"ab12\">")]
    [InlineData("Cette conversation fait suite à une session précédente. Résumé de cette session :\n\nRésumé\n\n" +
        "Tiens compte de ce contexte, puis réponds à mon message ci-dessous :\n\nEt la suite ?")]
    public void Parse_ReadsResumePromptAsSummaryThenMessage(string text)
    {
        var entries = TranscriptEntries.Parse(UserLine(text));
        Assert.Equal(2, entries.Count);
        Assert.Equal((TranscriptEntryKind.Summary, TranscriptEntries.ResumedNotice), (entries[0].Kind, entries[0].Title));
        Assert.EndsWith("\n\nRésumé", entries[0].Text);
        Assert.Equal((TranscriptEntryKind.Prompt, "Et la suite ?"), (entries[1].Kind, entries[1].Text));
    }

    /// <summary>Texte de reprise donné par HAICtor après un compactage, collé dans le terminal (balises pasted_content) ou non.</summary>
    [Theory]
    [InlineData("<pasted_content id=\"ab12\">\nThis conversation continues an earlier session. Summary of that session:\n\nRésumé\n</pasted_content id=\"ab12\">")]
    [InlineData("Cette conversation fait suite à une session précédente. Résumé de cette session :\n\nRésumé")]
    public void Parse_ReadsResumePromptAsSummary(string text)
    {
        var resumed = Assert.Single(TranscriptEntries.Parse(UserLine(text)));
        Assert.Equal((TranscriptEntryKind.Summary, TranscriptEntries.ResumedNotice), (resumed.Kind, resumed.Title));
        Assert.EndsWith("\n\nRésumé", resumed.Text);
        Assert.DoesNotContain("pasted_content", resumed.Text);

        var pasted = Assert.Single(TranscriptEntries.Parse(UserLine("<pasted_content id=\"cd34\">\nAutre texte\n</pasted_content id=\"cd34\">")));
        Assert.Equal(TranscriptEntryKind.Prompt, pasted.Kind);
    }

    /// <summary>Claude Code fait précéder un texte collé de deux sauts de ligne : la bulle n'en garde aucun.</summary>
    [Fact]
    public void Parse_TrimsLineBreaksAroundPastedPrompt()
    {
        var pasted = Assert.Single(TranscriptEntries.Parse(UserLine("\n\n<pasted_content id=\"d400\">\nLigne 1\nLigne 2\n</pasted_content id=\"d400\">\n")));
        Assert.Equal("Ligne 1\nLigne 2", pasted.Text);
    }

    [Theory]
    [InlineData("Read", "{\"file_path\":\"C:\\\\a.txt\",\"limit\":10}", "C:\\a.txt")]
    [InlineData("Grep", "{\"output_mode\":\"content\",\"pattern\":\"Foo\"}", "Foo")]
    [InlineData("WebFetch", "{\"prompt\":\"Résume\",\"url\":\"https://exemple.fr\"}", "https://exemple.fr")]
    [InlineData("Agent", "{\"description\":\"Ordre EtherCAT\",\"prompt\":\"Long\"}", "Ordre EtherCAT")]
    [InlineData("Autre", "{\"count\":3,\"name\":\"valeur\"}", "valeur")]
    [InlineData("Autre", "{\"count\":3}", "")]
    [InlineData("Autre", "pas du json", "")]
    public void ToolSummary_PicksTheMeaningfulParameter(string tool, string input, string expected) =>
        Assert.Equal(expected, ToolSummary.Of(tool, input));

    [Fact]
    public void ToolSummary_ShortensLongLines()
    {
        var summary = ToolSummary.Of("Bash", JsonSerializer.Serialize(new { command = new string('a', 500) }));
        Assert.Equal(ToolSummary.MaxLength + 3, summary.Length);
        Assert.EndsWith("...", summary);
    }

    [Fact]
    public void Tool_result_keeps_its_full_json_and_its_images()
    {
        var json = $$"""{"liste":[{{string.Join(",", Enumerable.Repeat("""{"nom":"x"}""", 3000))}}]}""";
        var entry = Assert.Single(TranscriptEntries.Parse(ToolResult("t1", text: json), mainConversation: true));
        Assert.True(entry.Text.Length < json.Length);
        Assert.Equal(json, entry.Json);
        Assert.Equal(HAICtor.Core.Chat.JsonResultView.MaxRows, HAICtor.Core.Chat.JsonResultView.TryCreate(entry.Json!)!.Rows.Count);
        Assert.Null(Assert.Single(TranscriptEntries.Parse(ToolResult("t2", text: "a.txt"), mainConversation: true)).Json);
        Assert.Null(HAICtor.Core.Chat.JsonResultView.TryCreate("[1, 2"));

        var data = Convert.ToBase64String([1, 2, 3]);
        var image = Assert.Single(Assert.Single(TranscriptEntries.Parse(ToolResult("t3", blocks:
        [
            new { type = "text", text = "Capture" },
            new { type = "image", source = new { type = "base64", media_type = "image/jpeg", data } },
        ]), mainConversation: true)).Images);
        Assert.Equal(new ToolImage("image/jpeg", data), image);
        using var temp = new TempDirectory();
        var path = image.SaveIn(temp.Path);
        Assert.EndsWith(".jpg", path);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
        Assert.Equal(path, image.SaveIn(temp.Path));
    }
}
