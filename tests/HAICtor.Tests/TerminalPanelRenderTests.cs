using System.Windows.Controls;
using System.Windows.Threading;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Panels;
using HAICtor.Sessions;
using HAICtor.Terminal.Controls;
using HAICtor.Terminal.Processes;
using HAICtor.Theming;
using static HAICtor.Tests.SubagentsPanelRenderTests;

namespace HAICtor.Tests;

/// <summary>
/// Rendu hors écran de l'onglet Terminal, en thème sombre et en français, avec cmd.exe comme shell : lancement au
/// premier affichage, arrêt du shell puis nouveau terminal, menu de la sélection.
/// </summary>
public sealed class TerminalPanelRenderTests
{
    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(20);
        }
        Assert.True(condition(), "Condition non atteinte dans le délai.");
    }

    [Fact]
    public void Panel_StartsWhenShownRestartsAfterExitDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            using var shell = new CommandShell(() => new TerminalLaunchSpec("cmd.exe", ["/q"], temp.Path), TerminalPalette.Dark);
            try
            {
                var panel = new TerminalPanel();
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 360, 300);
                Assert.Contains("Aucune session en cours n'est affichée.", VisibleTexts(host));

                // Session affichée, onglet masqué : rien n'est lancé tant que l'onglet n'est pas affiché.
                panel.Shell = shell;
                Assert.Null(shell.Terminal);
                panel.IsShown = true;
                Assert.True(shell.IsRunning);
                Assert.Same(shell.Terminal, ((ContentControl)panel.FindName("TerminalHost")).Content);

                // Le shell s'arrête : son écran reste, avec le message et le bouton de relance.
                // HasStopped devient vrai dès la mort du processus, avant que le panneau reçoive StateChanged :
                // attendre le message affiché, pas seulement l'arrêt.
                _ = shell.RunAsync("exit");
                PumpUntil(() => shell.HasStopped && VisibleTexts(host).Contains("Le terminal s'est arrêté."));
                var stopped = UiThread.Render(host, 360, 300, Path.Combine(captures, "terminal_stopped_dark.png"));
                Assert.True(UiThread.Luminance(stopped, 350, 290) < 80, "le fond doit être sombre");
                var texts = VisibleTexts(host);
                Assert.Contains("Le terminal s'est arrêté.", texts);
                Assert.Contains("Nouveau terminal", texts);

                // Nouveau terminal : un autre shell, le message disparaît.
                var first = shell.Terminal;
                ((Button)panel.FindName("NewTerminalButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Assert.True(shell.IsRunning);
                Assert.NotSame(first, shell.Terminal);
                UiThread.Render(host, 360, 300);
                Assert.DoesNotContain("Le terminal s'est arrêté.", VisibleTexts(host));

                // Menu du clic droit sur une sélection du terminal de Claude.
                var menu = TerminalPanel.CreateSelectionMenu(new TerminalControl());
                Assert.Equal(["Copier", "Exécuter dans le terminal"], menu.Items.Cast<MenuItem>().Select(item => (string)item.Header));
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
