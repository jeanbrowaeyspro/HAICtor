using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Sessions;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Détail de la mémoire : parts calculées du relevé, puis rendu hors écran (thème sombre, français).</summary>
public sealed class RamWindowRenderTests
{
    private const long Mb = 1024L * 1024;
    private const long Gb = 1024 * Mb;
    private static readonly DateTime Start = new(2026, 11, 20, 10, 0, 0);

    private static RamReport Report(int second, long sessionBytes) => new(Start.AddSeconds(second),
        [
            new RamRow(RamKind.Session, "Projet HAICtor : refonte du détail de la mémoire vive du PC", 3, sessionBytes, true),
            new RamRow(RamKind.Haictor, "HAICtor", 2, 600 * Mb, false),
            new RamRow(RamKind.Session, "Domotique", 2, 300 * Mb, false),
            new RamRow(RamKind.Claude, "Claude (1234)", 1, 400 * Mb, false),
            new RamRow(RamKind.Vibe, "vibe (5678)", 2, 100 * Mb, false),
        ], sessionBytes, 32 * Gb, 18 * Gb);

    [Fact]
    public void Report_SplitsPcMemoryByFamily()
    {
        var report = Report(0, 900 * Mb);
        Assert.Equal(1800 * Mb, report.HaictorGroupBytes);
        Assert.Equal(400 * Mb, report.BytesOf(RamKind.Claude));
        Assert.Equal(100 * Mb, report.BytesOf(RamKind.Vibe));
        Assert.Equal(18 * Gb - 2300 * Mb, report.OthersBytes);
        Assert.Equal(14 * Gb, report.PcFreeBytes);
        Assert.Equal(0, (report with { PcUsedBytes = 1 * Gb }).OthersBytes);
    }

    [Fact]
    public void History_KeepsTenMinutes()
    {
        var history = new RamHistory();
        var added = 0;
        history.Added += (_, _) => added++;
        history.Add(Report(0, Gb));
        history.Add(Report(300, Gb));
        history.Add(Report(601, Gb));
        Assert.Equal(3, added);
        Assert.Equal([300, 601], history.Reports.Select(report => (int)(report.Time - Start).TotalSeconds));
    }

    [Fact]
    public void Window_RendersGroupsCollapsedThenExpanded()
    {
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? Path.GetTempPath();
        UiThread.Run(() =>
        {
            var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            var history = new RamHistory();
            for (var second = 0; second <= 300; second += 3)
                history.Add(Report(second, (700 + second) * Mb));
            // Fenêtre jamais affichée : son contenu est rendu seul, hors écran.
            var window = new RamWindow(history);
            var root = (Grid)window.Content;
            window.Content = null;
            var host = new Border { Child = root };
            host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
            host.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
            try
            {
                UiThread.Render(host, 860, 700, Path.Combine(captures, "ram_collapsed_dark.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(root);
                Assert.Contains("PC : 18,0 Go utilisés sur 32,0 Go (56 %)", texts);
                Assert.Contains("HAICtor et ses sessions", texts);
                Assert.Contains("Claude hors HAICtor", texts);
                Assert.Contains("Vibe hors HAICtor", texts);
                Assert.Contains("Zoom sur HAICtor, Claude et Vibe", texts);
                Assert.Contains("Libre", texts);
                Assert.DoesNotContain("Domotique", texts);

                foreach (var toggle in ChatViewRenderTests.Descendants<ToggleButton>(root).Where(toggle => toggle is not CheckBox))
                    toggle.IsChecked = true;
                ChatViewRenderTests.Descendants<CheckBox>(root).Single().IsChecked = true;
                UiThread.Render(host, 860, 700, Path.Combine(captures, "ram_expanded_zoom_dark.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(root);
                Assert.Contains("Application HAICtor", texts);
                Assert.Contains("Domotique", texts);
                Assert.Contains("Claude (1234)", texts);
                Assert.Contains("vibe (5678)", texts);

                // Nom long affiché en entier à 860 px, et dépliage gardé au relevé suivant.
                var longName = ChatViewRenderTests.Descendants<TextBlock>(root).First(text => text.Text.StartsWith("Projet HAICtor"));
                var full = new TextBlock { Text = longName.Text, FontFamily = longName.FontFamily, FontSize = longName.FontSize, FontWeight = longName.FontWeight };
                full.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(longName.ActualWidth >= full.DesiredSize.Width - 0.5, "le nom ne doit pas être tronqué");
                history.Add(Report(303, Gb));
                UiThread.Render(host, 860, 700);
                Assert.Contains("Domotique", SubagentsPanelRenderTests.VisibleTexts(root));
            }
            finally
            {
                window.Close();
                Localizer.Instance.SetLanguage(LanguageChoice.English);
                System.Globalization.CultureInfo.CurrentCulture = previousCulture;
            }
        });
    }
}
