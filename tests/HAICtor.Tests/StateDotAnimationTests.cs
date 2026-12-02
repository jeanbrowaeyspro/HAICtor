using System.Windows;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Threading;
using HAICtor.Core.Model;

namespace HAICtor.Tests;

/// <summary>
/// Pastille d'état d'une session en cours : animée seulement quand elle est visible (une animation en boucle fait
/// redessiner toute la fenêtre).
/// </summary>
public sealed class StateDotAnimationTests
{
    [Fact]
    public void RunningDot_AnimatesOnlyWhileRunningAndVisible()
    {
        UiThread.Run(() =>
        {
            var styles = new ResourceDictionary { Source = new Uri("/HAICtor;component/Sidebar/StateDot.xaml", UriKind.Relative) };
            var dot = new Ellipse { Style = (Style)styles["StateDot"], Tag = SessionState.Running, DataContext = new object() };
            // Fenêtre jamais affichée (pas de WS_VISIBLE) : la pastille y a une source de présentation, donc IsVisible.
            using var source = new HwndSource(new HwndSourceParameters("Essai pastille") { Width = 50, Height = 50, WindowStyle = 0 })
            {
                RootVisual = dot,
            };
            Flush();
            Assert.True(dot.IsVisible);
            Assert.True(dot.HasAnimatedProperties);

            dot.Visibility = Visibility.Collapsed;
            Flush();
            Assert.False(dot.HasAnimatedProperties);

            dot.Visibility = Visibility.Visible;
            Flush();
            Assert.True(dot.HasAnimatedProperties);

            dot.Tag = SessionState.Idle;
            Flush();
            Assert.False(dot.HasAnimatedProperties);
        });
    }

    private static void Flush() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
