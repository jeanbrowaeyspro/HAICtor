using System.Windows.Controls;
using HAICtor.Chat;
using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Transcripts;
using HAICtor.Theming;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Question rapide (/btw) : Claude Code invisible sur une reprise jetable de la session, réponse dans une carte à part.</summary>
public sealed class SideQuestionTests
{
    private static readonly Guid SessionId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly CompactionSource Source =
        new("session.jsonl", SessionId, @"C:\Projet", new Dictionary<string, string>(), "claude-opus-5-5");

    private static (ChatViewModel Chat, RecordingConsole Console) Create(FakeBackgroundClaude claude, bool started = true)
    {
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder())
        {
            SideQuestions = new SideQuestions(claude, () => started ? Source : null),
        };
        chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, false), []);
        return (chat, console);
    }

    [Theory]
    [InlineData("/btw Quel fichier ?", "Quel fichier ?")]
    [InlineData("  /btw   sur\ndeux lignes ", "sur\ndeux lignes")]
    [InlineData("/btw", null)]
    [InlineData("/btwx question", null)]
    [InlineData("Question /btw ordinaire", null)]
    public void Typed_command_gives_the_question(string text, string? question) =>
        Assert.Equal(question, SideQuestions.QuestionOf(text));

    [Fact]
    public async Task Answer_comes_aside_without_reaching_the_session()
    {
        var answer = new TaskCompletionSource<BackgroundClaudeResult>();
        var claude = new FakeBackgroundClaude((_, _) => answer.Task);
        var (chat, console) = Create(claude);

        // L'agent travaille : la question part quand même, sans rien envoyer au terminal ni au fil.
        chat.Draft = "/btw Quel fichier as-tu modifié ?";
        await chat.SendAsync();
        Assert.Empty(console.Sent);
        Assert.Empty(chat.Items);
        Assert.Equal("", chat.Draft);
        var card = chat.SideQuestion!;
        Assert.Equal("Quel fichier as-tu modifié ?", card.Question);
        Assert.True(card.IsBusy);

        var request = claude.Requests.Single();
        Assert.Equal(SideQuestions.Reminder + "\n\nQuel fichier as-tu modifié ?", request.Input);
        Assert.Equal(
            ["-p", "--resume", SessionId.ToString("D"), "--fork-session", "--no-session-persistence", "--tools", "", "--output-format", "text",
                "--model", "claude-opus-5-5"],
            request.Arguments);
        Assert.Equal(@"C:\Projet", claude.Requests[0].WorkingDirectory);

        answer.SetResult(new BackgroundClaudeResult(0, "  `notes.txt`\n", ""));
        Assert.Equal("`notes.txt`", card.Answer);
        Assert.False(card.IsBusy);

        card.CloseCommand.Execute(null);
        Assert.Null(chat.SideQuestion);
    }

    [Fact]
    public async Task Failures_and_closing_show_in_the_card()
    {
        var (chat, _) = Create(new FakeBackgroundClaude());
        chat.Draft = "Pourquoi ?";
        chat.AskSideQuestionCommand.Execute(null);
        Assert.Equal("boom", chat.SideQuestion!.Error);

        // Session dont l'historique n'existe pas encore.
        var (unstarted, _) = Create(new FakeBackgroundClaude(), started: false);
        unstarted.Draft = "/btw Pourquoi ?";
        await unstarted.SendAsync();
        Assert.Equal("The conversation of this session cannot be read yet.", unstarted.SideQuestion!.Error);

        // Carte fermée avant la réponse : la réponse est abandonnée.
        var answer = new TaskCompletionSource<BackgroundClaudeResult>();
        CancellationToken token = default;
        var (closing, _) = Create(new FakeBackgroundClaude((_, cancel) =>
        {
            token = cancel;
            return answer.Task;
        }));
        closing.Draft = "Et ensuite ?";
        closing.AskSideQuestionCommand.Execute(null);
        var card = closing.SideQuestion!;
        card.CloseCommand.Execute(null);
        Assert.True(token.IsCancellationRequested);
        answer.SetResult(new BackgroundClaudeResult(0, "Trop tard", ""));
        Assert.Null(card.Answer);
        Assert.Null(closing.SideQuestion);

        // Sans Claude Code invisible (session de l'historique) : "/btw" reste un message ordinaire.
        var history = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
        Assert.False(history.CanAskSideQuestion);
    }

    [Fact]
    public void Card_and_message_actions_render_dark_and_french()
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
                var (chat, _) = Create(new FakeBackgroundClaude((_, _) => Task.FromResult(new BackgroundClaudeResult(0, "Le fichier **notes.txt**.", ""))));
                chat.Apply([.. new[] { Prompt("Modifie les notes", 1, uuid: "u1"), Assistant("end_turn", 100, 2) }
                    .SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true))], restarted: true);
                chat.Draft = "/btw Quel fichier ?";
                chat.SendCommand.Execute(null);

                var view = new ChatView { DataContext = chat };
                var host = new Border { Child = view };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_side_question_dark.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);

                Assert.Equal(System.Windows.Visibility.Visible, view.SideQuestionCard.Visibility);
                Assert.Contains("Question rapide : Quel fichier ?", Descendants<TextBlock>(view.SideQuestionCard)
                    .Select(block => new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text));
                Assert.Contains(Descendants<MarkdownViewer>(host), viewer => viewer.Markdown == "Le fichier **notes.txt**.");
                Assert.Equal(System.Windows.Visibility.Visible, view.QuickActionsButton.Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, view.QuickActionsPanel.Visibility);
                // Actions de la bulle : seulement au survol.
                Assert.DoesNotContain("Créer une commande", texts);
                Assert.DoesNotContain("Modifier", texts);
                Assert.DoesNotContain("Revenir ici", texts);

                chat.SideQuestion!.CloseCommand.Execute(null);
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_side_question_closed_dark.png"));
                Assert.Equal(System.Windows.Visibility.Collapsed, view.SideQuestionCard.Visibility);

                // Question rapide sous la flèche d'Envoyer. Menu éclair : commandes par origine.
                Assert.Equal(System.Windows.Visibility.Visible, view.SendOptionsButton.Visibility);
                // Bouton scindé : coins arrondis seulement à l'extérieur, menu avec envoi normal et question rapide.
                Assert.Equal(new System.Windows.CornerRadius(4, 0, 0, 4),
                    Descendants<Border>(view.SendButton).First(border => border.BorderThickness != default || border.Background != null).CornerRadius);
                Assert.Equal(new System.Windows.CornerRadius(0, 4, 4, 0),
                    Descendants<Border>(view.SendOptionsButton).First(border => border.BorderThickness != default || border.Background != null).CornerRadius);
                Assert.Equal(view.SendButton.ActualHeight, view.SendOptionsButton.ActualHeight);
                Assert.Equal(["Envoyer normalement", "Envoyer en question rapide (/btw)"],
                    view.SendOptionsButton.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header as string));
                var config = Path.Combine(temp.Path, "config");
                CustomCommands.Write(Path.Combine(config, "commands"), "publier-essai", "Fusionne les branches puis publie", "Publie.", null, null);
                chat.Input.SetProject(Path.Combine(temp.Path, "projet"), config);
                view.QuickActionsButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                for (var wait = 0; wait < 200 && chat.QuickActions.Items.Count == 0; wait++)
                {
                    Thread.Sleep(10);
                    view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                }
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_quick_actions_dark.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("Commandes personnelles", texts);
                Assert.Contains("/publier-essai", texts);
                Assert.Contains("Nouvelle commande...", texts);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    private static IEnumerable<T> Descendants<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject =>
        ChatViewRenderTests.Descendants<T>(root);
}
