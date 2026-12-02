using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Input;

namespace HAICtor.Terminal.Tests;

public class TerminalControlTests
{
    [Theory]
    [InlineData(Key.Up, ModifierKeys.None, false, "\e[A")]
    [InlineData(Key.Up, ModifierKeys.None, true, "\eOA")]
    [InlineData(Key.Left, ModifierKeys.Control, true, "\e[1;5D")]
    [InlineData(Key.Enter, ModifierKeys.None, false, "\r")]
    [InlineData(Key.Enter, ModifierKeys.Shift, false, "\e\r")]
    [InlineData(Key.Tab, ModifierKeys.Shift, false, "\e[Z")]
    [InlineData(Key.Escape, ModifierKeys.None, false, "\e")]
    [InlineData(Key.C, ModifierKeys.Control, false, "\x03")]
    [InlineData(Key.B, ModifierKeys.Alt, false, "\eb")]
    [InlineData(Key.Delete, ModifierKeys.None, false, "\e[3~")]
    [InlineData(Key.F5, ModifierKeys.None, false, "\e[15~")]
    [InlineData(Key.A, ModifierKeys.None, false, null)]
    [InlineData(Key.E, ModifierKeys.Control | ModifierKeys.Alt, false, null)]
    public void KeyEncoderFollowsXtermConventions(Key key, ModifierKeys modifiers, bool application, string? expected)
        => Assert.Equal(expected, KeyEncoder.Encode(key, modifiers, application));

    [Fact]
    public void RendersOffscreenAndFollowsSize()
    {
        RunOnSta(() =>
        {
            var connection = new FakeConnection();
            var control = new TerminalControl();
            control.Attach(connection);
            // Fenêtre jamais montrée : le terminal n'est redessiné que s'il est affiché (IsVisible).
            using var host = new HwndSource(new HwndSourceParameters("TerminalControlTests") { Width = 400, Height = 200 }) { RootVisual = control };
            Layout(control, 400, 200);
            Assert.True(control.IsVisible);

            Assert.Equal((control.Columns, control.Rows), connection.Size);
            Assert.True(control.Columns > 20 && control.Rows > 5);

            connection.Output("\e[41m  \e[0m█████ texte");
            // Le terminal est redessiné au plus toutes les 100 ms.
            PumpFor(TimeSpan.FromMilliseconds(300));
            var pixels = Capture(control);
            var background = TerminalPalette.Dark.Background;
            Assert.Contains(pixels, p => p != background);
            Assert.Contains(pixels, p => p.R > 150 && p.G < 50);
        });
    }

    [Fact]
    public void SendTextTypesThenSubmitsAndUsesBracketedPaste()
    {
        RunOnSta(() =>
        {
            var connection = new FakeConnection();
            var control = new TerminalControl { SubmitDelay = TimeSpan.Zero };
            control.Attach(connection);

            control.SendTextAsync("/compact", submit: true).GetAwaiter().GetResult();
            Assert.Equal(["/compact", "\r"], connection.Written);

            connection.Written.Clear();
            control.Emulator.Feed("\e[?2004h");
            control.SendTextAsync("ligne 1\nligne 2").GetAwaiter().GetResult();
            Assert.Equal(["\e[200~ligne 1\rligne 2\e[201~"], connection.Written);

            // Collage encadré accepté : un texte validé est collé, l'Entrée qui suit reste une validation.
            connection.Written.Clear();
            control.SendTextAsync("Bonjour", submit: true).GetAwaiter().GetResult();
            Assert.Equal(["\e[200~Bonjour\e[201~", "\r"], connection.Written);

            // Touche ou Entrée seule : tapées.
            connection.Written.Clear();
            control.SendTextAsync("\e").GetAwaiter().GetResult();
            control.SendTextAsync("", submit: true).GetAwaiter().GetResult();
            Assert.Equal(["\e", "", "\r"], connection.Written);

            // Une longue ligne est collée d'un bloc, puis validée.
            connection.Written.Clear();
            var longLine = new string('a', TerminalControl.PasteThreshold);
            control.SendTextAsync(longLine, submit: true).GetAwaiter().GetResult();
            Assert.Equal([$"\e[200~{longLine}\e[201~", "\r"], connection.Written);
        });
    }

    [Fact]
    public void ForwardsEmulatorResponses()
    {
        RunOnSta(() =>
        {
            var connection = new FakeConnection();
            var control = new TerminalControl();
            control.Attach(connection);
            connection.Output("\e[6n");
            Assert.Equal(["\e[1;1R"], connection.Written);
        });
    }

    [Fact]
    public void RunSelectionGivesTrimmedSelectedText()
    {
        RunOnSta(() =>
        {
            var control = new TerminalControl();
            control.Attach(new FakeConnection());
            Layout(control, 400, 200);
            control.Emulator.Feed("  git status   ");
            var requested = new List<string>();

            control.Select(new(0, 0), new(0, 20));
            Assert.False(control.RequestRunSelection());

            control.RunSelectionRequested += (_, text) => requested.Add(text);
            Assert.True(control.RequestRunSelection());
            Assert.Equal(["git status"], requested);
            Assert.False(control.RequestRunSelection());
        });
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Width = width;
        element.Height = height;
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        DoEvents();
    }

    private static Color[] Capture(FrameworkElement element)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var stride = bitmap.PixelWidth * 4;
        var bytes = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(bytes, stride, 0);
        return Enumerable.Range(0, bytes.Length / 4).Select(i => Color.FromRgb(bytes[(i * 4) + 2], bytes[(i * 4) + 1], bytes[i * 4])).ToArray();
    }

    private static void DoEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Traite les messages du dispatcher pendant une durée (minuteries comprises).</summary>
    private static void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw new Xunit.Sdk.XunitException(error.ToString());
        }
    }

    private sealed class FakeConnection : ITerminalConnection
    {
        public event Action<string>? OutputReceived;

        public List<string> Written { get; } = [];

        public (int Columns, int Rows) Size { get; private set; }

        public void Output(string text) => OutputReceived?.Invoke(text);

        public void Write(string text) => Written.Add(text);

        public void Resize(int columns, int rows) => Size = (columns, rows);
    }
}
