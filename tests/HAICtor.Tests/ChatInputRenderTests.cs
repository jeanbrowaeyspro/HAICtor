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
}
