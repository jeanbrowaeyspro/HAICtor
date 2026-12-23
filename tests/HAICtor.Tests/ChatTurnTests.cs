using System.Windows;
using System.Windows.Controls;
using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Transcripts;
using HAICtor.Theming;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Tour de Claude dans le chat : réflexion repliée, carte des tâches.</summary>
public sealed class ChatTurnTests
{
    private static IReadOnlyList<TranscriptEntry> Entries(params string[] lines) =>
        lines.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList();

    private static ChatViewModel Create() => new(new RecordingConsole(), new RecordingResponder());

    private static TranscriptSnapshot Snapshot(params TranscriptTask[] tasks) =>
        new(SessionState.Running, null, null, 200_000, [], tasks);

    [Fact]
    public void Tool_calls_are_steps_grouped_with_the_thinking_between_two_texts()
    {
        var chat = Create();
        chat.Apply(Entries(
            Prompt("Liste", 1),
            Assistant("tool_use", 100, 2, blocks: [Thinking("Je dois lister."), ToolUse("t1", "Bash", new { command = "ls", description = "Lister le dossier" })]),
            ToolResult("t1", seconds: 2),
            Assistant("tool_use", 100, 3, blocks: [Thinking("  Puis compter.  "), ToolUse("t2", "Read", new { file_path = "C:/projet/a.txt" })]),
            Assistant("end_turn", 100, 4, blocks: [Thinking(" "), TextBlock("Deux fichiers.")])), restarted: true);

        // Réflexion vide ignorée ; la réflexion d'avant le premier outil rejoint les étapes, sans paramètres ni résultat.
        Assert.Collection(chat.Items,
            item => Assert.IsType<ChatPromptItem>(item),
            item => Assert.IsType<ChatStepsItem>(item),
            item => Assert.IsType<ChatReplyItem>(item));
        var steps = (ChatStepsItem)chat.Items[1];
        Assert.Collection(steps.Entries,
            entry => Assert.Equal("Je dois lister.", Assert.IsType<ChatThinkingItem>(entry).Text),
            entry => Assert.Equal(("Running command", "Lister le dossier", true), (((ChatStepItem)entry).Label, ((ChatStepItem)entry).Text, ((ChatStepItem)entry).Call.HasResult)),
            entry => Assert.Equal("Puis compter.", Assert.IsType<ChatThinkingItem>(entry).Text),
            entry => Assert.Equal(("Reading", "a.txt", false), (((ChatStepItem)entry).Label, ((ChatStepItem)entry).Text, ((ChatStepItem)entry).Call.HasResult)));
        Assert.Equal(2, steps.StepCount);
        Assert.Equal(2, chat.Commands.Count);
        // Lu hors d'un tour : replié ; déplié au clic.
        Assert.False(steps.IsExpanded);
        steps.ToggleCommand.Execute(null);
        Assert.True(steps.IsExpanded);
    }

    [Fact]
    public void Steps_stay_open_while_Claude_works_and_fold_when_the_turn_ends()
    {
        var chat = Create();
        chat.Apply(Entries(Prompt("Liste", 1)), restarted: true);
        var running = new HookSnapshot(SessionState.Running, DateTimeOffset.Now, false);
        chat.ApplyRelay(running, []);
        chat.ApplyActivity(new SessionActivity(running));
        chat.Apply(Entries(Assistant("tool_use", 100, 2, blocks: [ToolUse("t1", "mcp__codesys__lire", new { })])), restarted: false);
        var steps = Assert.IsType<ChatStepsItem>(chat.Items[^1]);
        Assert.True(steps.IsExpanded);
        Assert.Equal("codesys - lire", ((ChatStepItem)steps.Entries[0]).Label);

        // Étape en cours sur la ligne d'activité, puis "L'agent travaille…" une fois son résultat lu.
        Assert.StartsWith("codesys - lire", chat.Work.Message);
        chat.Apply(Entries(ToolResult("t1", seconds: 3)), restarted: false);
        Assert.Equal(Localizer.Instance["The agent is working…"], chat.Work.Message);

        // Texte de Claude après les étapes : elles se replient ; fin du tour : les suivantes aussi.
        chat.Apply(Entries(Assistant("tool_use", 100, 4, blocks: [TextBlock("Je lis."), ToolUse("t2", "Grep", new { pattern = "x" })])), restarted: false);
        Assert.False(steps.IsExpanded);
        var last = Assert.IsType<ChatStepsItem>(chat.Items[^1]);
        Assert.True(last.IsExpanded);
        chat.ApplyRelay(new HookSnapshot(SessionState.Finished, DateTimeOffset.Now, false), []);
        Assert.False(last.IsExpanded);
    }

    [Fact]
    public void Work_line_follows_the_turn_of_a_session_without_activity()
    {
        var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), transcriber: new AgentDictationTests.FakeTranscriber());

        chat.ApplyRelay(new HookSnapshot(SessionState.Running, DateTimeOffset.Now, false), []);
        Assert.True(chat.Work.IsWorking);
        Assert.Equal(Localizer.Instance["The agent is working…"], chat.Work.Message);

        chat.ApplyRelay(new HookSnapshot(SessionState.Idle, DateTimeOffset.Now, false), []);
        Assert.False(chat.Work.IsWorking);
    }

    [Fact]
    public void Files_sent_by_SendUserFile_are_shown_in_the_thread()
    {
        var chat = Create();
        chat.Apply(Entries(
            Prompt("Montre", 1),
            Assistant("tool_use", 100, 2, blocks: [ToolUse("t1", "SendUserFile",
                new { files = new[] { @"C:\captures\avant.png", @"C:\captures\note.pdf" }, caption = "Avant / après", status = "normal" })]),
            Assistant("tool_use", 100, 3, blocks: [ToolUse("t2", "SendUserFile", new { files = Array.Empty<string>(), status = "normal" })])),
            restarted: true);

        // Un appel sans fichier n'ajoute rien ; l'appel reste aussi dans l'onglet Commandes.
        var files = Assert.IsType<ChatFilesItem>(chat.Items[1]);
        Assert.Equal(2, chat.Items.Count);
        Assert.Equal("Avant / après", files.Caption);
        Assert.Equal(["avant.png", "note.pdf"], files.Files.Select(file => file.Name));
        Assert.Equal(2, chat.Commands.Count);
    }

    [Fact]
    public void Task_card_shows_the_latest_list_until_everything_is_done()
    {
        var chat = Create();
        var list = chat.TaskList;
        Assert.False(list.IsVisible);

        var read = new TranscriptTask("1", "Lire", null, TranscriptTaskStatus.Completed);
        var test = new TranscriptTask("2", "Tester", "Teste", TranscriptTaskStatus.InProgress);
        var activity = new SessionActivity(Transcript: Snapshot(read, test));
        chat.ApplyActivity(activity);
        Assert.Equal((true, 1, 2), (list.IsVisible, list.Done, list.Total));
        Assert.Equal([read, test], list.Tasks);

        // Même liste relue : rien ne bouge ; sans lecture du .jsonl, la carte garde sa liste.
        var changes = 0;
        list.Tasks.CollectionChanged += (_, _) => changes++;
        chat.ApplyActivity(activity with { Transcript = Snapshot(read, test with { }) });
        chat.ApplyActivity(new SessionActivity());
        Assert.Equal(0, changes);
        Assert.Equal(2, list.Total);

        chat.ApplyActivity(activity with { Transcript = Snapshot(read, test with { Status = TranscriptTaskStatus.Completed }) });
        Assert.Equal((false, 2), (list.IsVisible, list.Done));
    }

    [Fact]
    public void Thinking_and_task_card_render_folded_then_open_dark_and_french()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = Create();
                chat.Apply(Entries(
                    Prompt("Lance les tests", 1),
                    Assistant("end_turn", 100, 2, blocks: [Thinking("Il faut d'abord compiler."), TextBlock("Je compile.")]),
                    Assistant("tool_use", 100, 3, blocks: [ToolUse("t1", "Bash", new { command = "dotnet build", description = "Compiler la solution" })])),
                    restarted: true);
                chat.ApplyActivity(new SessionActivity(Transcript: Snapshot(
                    new TranscriptTask("1", "Compiler", null, TranscriptTaskStatus.Completed),
                    new TranscriptTask("2", "Lancer les tests", null, TranscriptTaskStatus.InProgress),
                    new TranscriptTask("3", "Corriger", null, TranscriptTaskStatus.Pending)))
                {
                    Screen = new TerminalScreen(InputBox: true),
                });

                var host = new Border { Child = new ChatView { DataContext = chat } };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 500, Path.Combine(captures, "chat_thinking_tasks_dark.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("Réflexion", texts);
                Assert.Contains("Tâches 1/3", texts);
                Assert.Contains("1 étape", texts);
                Assert.DoesNotContain("Compiler la solution", texts);
                var thinking = ChatViewRenderTests.Descendants<TextBox>(host).Single(box => box.Text == "Il faut d'abord compiler.");
                Assert.Equal(Visibility.Collapsed, thinking.Visibility);
                var tasks = ChatViewRenderTests.Descendants<ItemsControl>(host).Single(list => list.Name == "List");
                Assert.Equal(Visibility.Collapsed, tasks.Visibility);

                ((ChatThinkingItem)chat.Items[1]).ToggleCommand.Execute(null);
                chat.TaskList.ToggleCommand.Execute(null);
                UiThread.Render(host, 640, 500, Path.Combine(captures, "chat_thinking_tasks_open_dark.png"));
                Assert.Equal(Visibility.Visible, thinking.Visibility);
                Assert.Equal(Visibility.Visible, tasks.Visibility);
                ((ChatStepsItem)chat.Items[^1]).ToggleCommand.Execute(null);
                UiThread.Render(host, 640, 500, Path.Combine(captures, "chat_thinking_tasks_open_dark.png"));
                Assert.Contains("Corriger", SubagentsPanelRenderTests.VisibleTexts(host));
                Assert.Contains("Commande", SubagentsPanelRenderTests.VisibleTexts(host));
                Assert.Contains("Compiler la solution", SubagentsPanelRenderTests.VisibleTexts(host));

                // Réglage "afficher la réflexion" décoché : le bloc disparaît du fil.
                ChatDisplay.Instance.ShowThinking = false;
                UiThread.Render(host, 640, 500, Path.Combine(captures, "chat_thinking_hidden_dark.png"));
                Assert.DoesNotContain("Réflexion", SubagentsPanelRenderTests.VisibleTexts(host));
            }
            finally
            {
                ChatDisplay.Instance.ShowThinking = true;
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
