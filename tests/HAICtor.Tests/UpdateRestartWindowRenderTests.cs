using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Core.Updates;
using HAICtor.Theming;
using HAICtor.Updates;

namespace HAICtor.Tests;

/// <summary>Fenêtre de mise à jour : contenu rendu hors écran, sans la montrer (elle lancerait l'installeur).</summary>
public sealed class UpdateRestartWindowRenderTests
{
    [Fact]
    public void ShowsClosingStepWithProgressAndNoButton()
    {
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? Path.GetTempPath();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            try
            {
                using var theme = new ThemeManager(UiThread.Application);
                theme.Apply(ThemeChoice.Dark);
                var window = new UpdateRestartWindow(new UpdateRestartRequest("setup.exe", "1.4.10", 0, "HAICtor.exe"));
                var content = (StackPanel)window.Content;
                window.Content = null;
                var host = new Border { Child = content };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                UiThread.Render(host, 470, 140, Path.Combine(captures, "update_restart.png"));

                Assert.Equal("Fermeture de HAICtor...", content.Children.OfType<TextBlock>().Single().Text);
                Assert.Equal(Visibility.Visible, content.Children.OfType<ProgressBar>().Single().Visibility);
                Assert.Equal(Visibility.Collapsed, content.Children.OfType<StackPanel>().Single().Visibility);
                window.Close();
            }
            finally
            {
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
