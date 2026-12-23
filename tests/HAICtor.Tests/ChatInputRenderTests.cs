using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HAICtor.Chat;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Liste de la saisie rendue hors écran, et touches qu'elle prend.</summary>
public sealed class ChatInputRenderTests
{
    [Theory]
    [InlineData(Key.Tab, ModifierKeys.Shift, InputKey.ShiftTab)]
    [InlineData(Key.R, ModifierKeys.Control, InputKey.Search)]
    [InlineData(Key.Escape, ModifierKeys.None, InputKey.Escape)]
    [InlineData(Key.Enter, ModifierKeys.Shift, null)]
    [InlineData(Key.Up, ModifierKeys.Control, null)]
    public void Keys_of_the_input(Key key, ModifierKeys modifiers, InputKey? expected) =>
        Assert.Equal(expected, ChatInputKeys.From(key, modifiers));

    [Fact]
    public void Completion_list_shows_above_the_input_with_descriptions()
    {
        using var temp = new TempDirectory();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                var view = new ChatView { DataContext = chat };
                var host = new Border { Child = view };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 500, Path.Combine(temp.Path, "closed.png"));
                Assert.Equal(Visibility.Collapsed, view.Completions.Visibility);

                chat.Input.Completion.Show(CompletionFilter.Filter(
                    BuiltInCommands.All.Select(command => new CompletionItem("/" + command.Name, Localizer.Instance[command.Description], CompletionKind.Command)),
                    "comp"));
                UiThread.Render(host, 640, 500, Path.Combine(temp.Path, "open.png"));

                Assert.Equal(Visibility.Visible, view.Completions.Visibility);
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("/compact", texts);
                Assert.Contains("Effacer la conversation en gardant un résumé dans le contexte", texts);
                Assert.True(view.Completions.TranslatePoint(new Point(), host).Y < view.InputBox.TranslatePoint(new Point(), host).Y);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    /// <summary>Bouton de la conversation vocale : à gauche du micro, seulement pour un agent qui parle, message d'échec sous la saisie.</summary>
    [Theory]
    [InlineData(ThemeChoice.Dark, LanguageChoice.French, "La conversation avec Codex s'est arrêtée : réseau coupé")]
    [InlineData(ThemeChoice.Light, LanguageChoice.English, "The conversation with Codex stopped: réseau coupé")]
    public void Conversation_button_sits_beside_the_microphone(ThemeChoice choice, LanguageChoice language, string message)
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(language);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(choice);
            try
            {
                var voice = new ChatConversationTests.FakeConversation();
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder(), transcriber: new AgentDictationTests.FakeTranscriber(),
                    agentName: "Codex", conversation: voice);
                chat.Ready();
                chat.SetDraft(string.Join(" ", Enumerable.Repeat("Texte assez long pour passer sous les boutons de la saisie.", 4)));
                var view = new ChatView { DataContext = chat };
                var host = new Border { Child = view };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                void Capture(string state) => UiThread.Render(host, 640, 260, Path.Combine(captures, $"conversation-{choice}-{state}.png"));
                Capture("repos");
                Assert.Equal(Visibility.Visible, view.ConversationButton.Visibility);
                Assert.True(view.ConversationButton.TranslatePoint(new Point(view.ConversationButton.ActualWidth, 0), host).X
                    <= view.MicButton.TranslatePoint(new Point(), host).X);

                view.ConversationButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Capture("ouverture");
                Assert.Equal(ConversationState.Opening, chat.Conversation!.State);
                voice.Listen();
                Capture("ecoute");
                voice.Fail("réseau coupé");
                Capture("echec");
                Assert.Contains(message, SubagentsPanelRenderTests.VisibleTexts(host));

                view.DataContext = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                Capture("claude");
                Assert.Equal(Visibility.Collapsed, view.ConversationButton.Visibility);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
