using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HAICtor.Chat;
using HAICtor.Core.Settings;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Rendu WPF du Markdown, hors écran.</summary>
public sealed class MarkdownRendererTests
{
    private const string Sample = """
        # Réglage

        Texte avec **gras**, *italique*, `code` et [lien](https://exemple.fr) ou [fichier](file:///C:/a.txt).

        - un
        - deux

        ```pascal
        IF a THEN
            b := TRUE;
        END_IF
        ```

        > citation

        | Axe | Cote |
        |---|---:|
        | X | 12 |

        ---
        """;

    [Fact]
    public void Viewer_RendersBlocksWithThemeBrushes()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "markdown_dark.png");
        UiThread.Run(() =>
        {
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var viewer = new MarkdownViewer { FontSize = 14, Markdown = Sample };
                var host = new Border { Child = viewer, Padding = new Thickness(8) };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");

                var bitmap = UiThread.Render(host, 700, 600, png);

                Assert.True(UiThread.Luminance(bitmap, 690, 590) < 80, "le fond doit être sombre");
                Assert.True(viewer.ActualHeight > 200, "le texte doit prendre sa hauteur");
                var blocks = viewer.Document.Blocks.ToList();
                Assert.Collection(blocks,
                    block => Assert.Equal(14 * 1.45, ((Paragraph)block).FontSize, 3),
                    block => Assert.IsType<Paragraph>(block),
                    block => Assert.Equal(2, ((List)block).ListItems.Count),
                    block => Assert.Equal(UiFonts.Monospace, ((Paragraph)((Section)block).Blocks.LastBlock).FontFamily),
                    block => Assert.IsType<Section>(block),
                    block => Assert.Equal(2, ((Table)block).Columns.Count),
                    block => Assert.Equal(new Thickness(0, 0, 0, 1), ((Paragraph)block).BorderThickness));
                Assert.Equal(0, blocks[0].Margin.Top);

                // Seul le lien web devient un lien cliquable.
                var hyperlink = Assert.Single(((Paragraph)blocks[1]).Inlines.OfType<Hyperlink>());
                Assert.Equal(new Uri("https://exemple.fr"), hyperlink.NavigateUri);
                Assert.Equal(UiThread.Application.Resources["HaictorLinkBrush"], hyperlink.Foreground);

                // Code sur plusieurs lignes : retraits gardés, barre du langage et du bouton Copier au-dessus.
                var codeSection = (Section)blocks[3];
                var codeParagraph = codeSection.Blocks.LastBlock;
                var code = new TextRange(codeParagraph.ContentStart, codeParagraph.ContentEnd).Text;
                Assert.Contains("    b := TRUE;", code);
                Assert.Equal(UiThread.Application.Resources["HaictorCodeBackgroundBrush"], codeSection.Background);
                var header = (DockPanel)((BlockUIContainer)codeSection.Blocks.FirstBlock).Child;
                Assert.Equal("pascal", header.Children.OfType<TextBlock>().Single().Text);
                var copy = header.Children.OfType<Button>().Single();
                Assert.True(copy.ActualWidth > 0, "le bouton Copier doit être affiché");
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
            }
        });
    }

    [Fact]
    public void ShellBlock_RunButtonOnlyWhereACommandIsHandled()
    {
        UiThread.Run(() =>
        {
            const string markdown = "```\n! gh auth status\n```";
            string? ran = null;
            var session = new Border { Child = new MarkdownViewer { FontSize = 14, Markdown = markdown } };
            MarkdownRenderer.SetRunInShell(session, command =>
            {
                ran = command;
                return Task.CompletedTask;
            });
            var history = new MarkdownViewer { FontSize = 14, Markdown = markdown };
            UiThread.Render(session, 500, 200, null);
            UiThread.Render(history, 500, 200, null);

            var run = RunButton((MarkdownViewer)session.Child);
            Assert.Equal(Visibility.Visible, run.Visibility);
            run.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal("gh auth status", ran);
            Assert.Equal(Visibility.Collapsed, RunButton(history).Visibility);
        });

        static Button RunButton(MarkdownViewer viewer)
        {
            var header = (DockPanel)((BlockUIContainer)((Section)viewer.Document.Blocks.FirstBlock).Blocks.FirstBlock).Child;
            return header.Children.OfType<Button>().Single(button => button.Tag is "Run");
        }
    }

    [Fact]
    public void Viewer_ShowsLocalImagesReducedAndAltTextOtherwise()
    {
        using var temp = new TempDirectory();
        var image = Path.Combine(temp.Path, "capture écran.png");
        var text = Path.Combine(temp.Path, "notes.txt");
        File.WriteAllText(text, "texte");
        UiThread.Run(() =>
        {
            var pixels = new byte[800 * 200 * 4];
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(800, 200, 96, 96, PixelFormats.Bgra32, null, pixels, 800 * 4)));
            using (var file = File.Create(image))
                encoder.Save(file);

            var viewer = new MarkdownViewer
            {
                FontSize = 14,
                Markdown = $"![capture](<{image}>) ![absente]({Path.Combine(temp.Path, "absente.png")}) ![notes]({text}) ![web](https://exemple.fr/a.png)",
            };
            UiThread.Render(viewer, 700, 400, null);

            var inlines = ((Paragraph)viewer.Document.Blocks.FirstBlock).Inlines.ToList();
            var picture = (Image)((InlineUIContainer)inlines[0]).Child;
            Assert.Equal(image, picture.ToolTip);
            Assert.Equal(image, ImageMenu.GetPath(picture));
            Assert.NotNull(picture.ContextMenu);
            Assert.Equal(MarkdownRenderer.PictureMaxWidth, picture.ActualWidth, 0.01);
            // Fichier absent, autre type de fichier, adresse du web : le texte de remplacement.
            Assert.Equal(["absente", "notes", "web"],
                inlines.OfType<Span>().Select(span => new TextRange(span.ContentStart, span.ContentEnd).Text));
        });
    }

    [Theory]
    [InlineData("https://exemple.fr/a", true)]
    [InlineData("mailto:jean@exemple.fr", true)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("chemin/relatif", false)]
    public void SafeUri_AllowsOnlyWebAndMail(string url, bool allowed) =>
        Assert.Equal(allowed, MarkdownRenderer.SafeUri(url) is not null);
}
