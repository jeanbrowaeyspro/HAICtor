using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace HAICtor.Tests;

/// <summary>
/// Thread STA unique qui porte l'objet Application des tests d'interface (un seul par processus).
/// Rien n'est jamais affiché : les vues sont mesurées et rendues hors écran.
/// </summary>
internal static class UiThread
{
    private static readonly Lazy<(Dispatcher Dispatcher, Application Application)> Instance = new(Start);

    public static Application Application => Instance.Value.Application;

    public static void Run(Action action) => Instance.Value.Dispatcher.Invoke(action);

    public static T Run<T>(Func<T> func) => Instance.Value.Dispatcher.Invoke(func);

    private static (Dispatcher, Application) Start()
    {
        var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        Application? application = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "Tests IHM",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (dispatcher!, application!);
    }

    /// <summary>Mesure, dispose et rend un élément hors écran, puis enregistre la capture en PNG.</summary>
    public static BitmapSource Render(FrameworkElement element, int width, int height, string? pngPath = null)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        if (pngPath is not null)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(pngPath);
            encoder.Save(file);
        }
        return bitmap;
    }

    /// <summary>Luminosité moyenne (0 à 255) d'un pixel.</summary>
    public static double Luminance(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return (pixel[0] + pixel[1] + pixel[2]) / 3.0;
    }
}
