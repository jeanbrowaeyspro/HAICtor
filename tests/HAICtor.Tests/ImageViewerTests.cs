using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HAICtor.Chat;
using HAICtor.Core.Chat;
using HAICtor.Core.Settings;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Visionneuse des images du fil, hors écran : galerie de la conversation, navigation, zoom, fermeture.</summary>
public sealed class ImageViewerTests
{
    [Fact]
    public void ChatImages_ListsThreadImagesInOrderOnce()
    {
        using var temp = new TempDirectory();
        var (a, b, c) = (Png(temp, "a.png", 10, 10), Png(temp, "b.png", 10, 10), Png(temp, "c.png", 10, 10));
        var notes = Path.Combine(temp.Path, "notes.txt");
        File.WriteAllText(notes, "texte");
        var now = DateTimeOffset.Now;

        var paths = ChatImages.Paths(
        [
            new ChatPromptItem(now, ChatMessage.Compose("voir", [a, notes])),
            new ChatReplyItem(now, $"![b](<{b}>)\n\n- ![a](<{a}>)\n\n| x |\n|---|\n| ![c](<{c}>) |\n\n![web](https://exemple.fr/d.png)"),
            new ChatFilesItem(now, null, [c, notes]),
        ]);

        Assert.Equal([a, b, c], paths);
    }

    [Fact]
    public void Viewer_FitsNavigatesZoomsAndCloses()
    {
        using var temp = new TempDirectory();
        var a = Png(temp, "a.png", 2000, 1000);
        var b = Png(temp, "b.png", 100, 50);
        var broken = Path.Combine(temp.Path, "abime.png");
        File.WriteAllText(broken, "pas une image");
        var alone = Png(temp, "seule.png", 20, 20);
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            var origin = new Border();
            var viewer = new ImageViewer();
            var root = new Grid { Children = { origin, viewer } };
            root.AddHandler(ImageViewer.RequestEvent, new RoutedEventHandler((_, e) =>
            {
                e.Handled = true;
                viewer.Show(((ImageViewRequestEventArgs)e).Path, [a, b, broken]);
            }));

            ImageViewer.Request(origin, b);
            Assert.True(viewer.IsOpen);
            Assert.Equal(b, viewer.Current);
            Assert.Equal("2 / 3", viewer.Position.Text);

            viewer.Move(-1);
            UiThread.Render(root, 800, 600, Path.Combine(captures, "image_viewer.png"));
            // Grande image ajustée à la fenêtre, marges déduites ; petite image laissée à sa taille.
            Assert.True(viewer.Picture.ActualWidth <= 800 - 128 + 0.01);
            Assert.Equal(1, viewer.Scale);

            viewer.ZoomAt(2, new Point(10, 10));
            Assert.Equal(2, viewer.Scale, 3);
            viewer.ZoomAt(1000, new Point(10, 10));
            Assert.Equal(ImageViewer.MaxZoom, viewer.Scale, 3);
            viewer.ZoomAt(0.001, new Point(10, 10));
            Assert.Equal(Matrix.Identity, viewer.Zoom.Matrix);

            viewer.ZoomAt(3, new Point(10, 10));
            viewer.Move(-1);
            Assert.Equal(broken, viewer.Current);
            Assert.Equal(1, viewer.Scale);
            Assert.Equal(Visibility.Visible, viewer.Unreadable.Visibility);
            viewer.Move(1);
            Assert.Equal(a, viewer.Current);

            viewer.Close();
            Assert.False(viewer.IsOpen);
            Assert.Null(viewer.Picture.Source);

            // Image absente de la galerie : montrée seule, sans flèches ni rang.
            viewer.Show(alone, [a, b]);
            Assert.Equal(alone, viewer.Current);
            Assert.Equal("", viewer.Position.Text);
            Assert.Equal(Visibility.Collapsed, viewer.NextButton.Visibility);
        });
    }

    [Fact]
    public void ImageMenu_CopiesOnClick()
    {
        UiThread.Run(() =>
        {
            var copies = 0;
            var picture = new Image();
            ImageMenu.Attach(picture, () => copies++);
            var item = Assert.IsType<MenuItem>(Assert.Single(picture.ContextMenu!.Items));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(1, copies);
            Assert.NotNull(new ImageViewer().Picture.ContextMenu);
        });
    }

    private static string Png(TempDirectory temp, string name, int width, int height)
    {
        var path = Path.Combine(temp.Path, name);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat((byte)0xB0, width * height * 4).ToArray(), width * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }
}
