using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using HAICtor.Chat;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Recherche dans le fil, rendue hors écran : barre, surlignage des occurrences et défilement vers la courante.</summary>
public sealed class ChatSearchRenderTests
{
    [Fact]
    public void Search_highlights_visible_matches_and_scrolls_to_the_current_one()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            try
            {
                using var theme = new ThemeManager(UiThread.Application);
                theme.Apply(ThemeChoice.Dark);
                var now = DateTimeOffset.Now;
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.Items.Add(new ChatPromptItem(now, "Ouvre la vanne du circuit"));
                for (var i = 0; i < 30; i++)
                    chat.Items.Add(new ChatReplyItem(now, $"Réponse {i} sans le mot cherché."));
                chat.Items.Add(new ChatReplyItem(now, "La **vanne** est ouverte, la vanne 2 aussi.\n\n- reste la vanne 3"));

                var view = new ChatView { DataContext = chat };
                var host = new Border { Child = view };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 640, 700);

                Assert.True(view.OpenSearch());
                chat.Search.Query = "vanne";
                Pump();
                var image = UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_search.png"));

                // Fil en bas : la recherche part du haut visible, donc de la dernière réponse (3 occurrences).
                Assert.Equal("2 / 4", chat.Search.Counter);
                var marks = view.SearchMarks.Marks;
                Assert.Equal(3, marks.Count);
                var current = Assert.Single(marks, mark => mark.Current).Rect;
                Assert.InRange(current.Width, 25, 80);
                var pixel = UiThread.Luminance(image, (int)current.X + 3, (int)(current.Y + current.Height / 2));
                Assert.True(pixel > 60, "l'occurrence courante doit être surlignée");

                // Précédente : la première, dans la bulle tout en haut du fil, amenée à l'écran.
                chat.Search.PreviousCommand.Execute(null);
                Pump();
                UiThread.Render(host, 640, 700, Path.Combine(captures, "chat_search_first.png"));
                Assert.Equal("1 / 4", chat.Search.Counter);
                var first = Assert.Single(view.SearchMarks.Marks, mark => mark.Current).Rect;
                Assert.InRange(first.Top, 0, 700);
                var prompt = ChatViewRenderTests.Descendants<TextBox>(host).Single(box => box.Text == "Ouvre la vanne du circuit");
                var promptBounds = prompt.TransformToVisual(view.SearchMarks).TransformBounds(new Rect(prompt.RenderSize));
                Assert.True(promptBounds.Contains(first.TopLeft), "la marque doit être sur le message");

                // Échap : barre fermée, plus de surlignage.
                chat.Search.CloseCommand.Execute(null);
                Pump();
                Assert.Empty(view.SearchMarks.Marks);
                Assert.Equal(Visibility.Collapsed, view.SearchBar.Visibility);
            }
            finally
            {
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    private static void Pump()
    {
        for (var i = 0; i < 3; i++)
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }
}
