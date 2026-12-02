using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Localization;
using HAICtor.Core.Memory;
using HAICtor.Core.Settings;
using HAICtor.Core.Transcripts;
using HAICtor.Panels;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Vue mémoire : plan des titres, fichiers lus dans un dossier temporaire, relecture, rendu hors écran.</summary>
public sealed class MemoryTests
{
    private const string Sample =
        "Introduction\n"
        + "# Titre\n"
        + "Texte du titre\n"
        + "## Partie A\n"
        + "### Détail\n"
        + "#### Profond\n"
        + "Texte profond\n"
        + "```\n"
        + "# pas un titre\n"
        + "```\n"
        + "## Notes C# ##\n"
        + "Fin\n";

    [Fact]
    public void Parse_BuildsTreeOfHeadings()
    {
        var sections = MarkdownOutline.Parse(Sample.Replace("\n", "\r\n"));

        var top = Assert.Single(sections);
        Assert.Equal("Titre", top.Title);
        Assert.StartsWith("# Titre\nTexte du titre", top.Text);
        Assert.EndsWith("Fin", top.Text);
        Assert.Equal(new[] { "Partie A", "Notes C#" }, top.Children.Select(s => s.Title));
        var detail = Assert.Single(top.Children[0].Children);
        Assert.Equal(3, detail.Level);
        Assert.Empty(detail.Children);
        Assert.Contains("#### Profond", detail.Text);
        Assert.Contains("# pas un titre", detail.Text);
        Assert.Equal("## Notes C# ##\nFin", top.Children[1].Text);
    }

    [Fact]
    public void ProjectScope_ListsInstructionsThenMemory_AndKeepsStateOnRefresh()
    {
        using var temp = new TempDirectory();
        var work = Directory.CreateDirectory(Path.Combine(temp.Path, "Mon projet")).FullName;
        var projects = Path.Combine(temp.Path, "projects");
        var memory = Directory.CreateDirectory(Path.Combine(projects, TranscriptLocator.EncodeFolder(work), "memory")).FullName;
        Directory.CreateDirectory(Path.Combine(work, ".claude"));
        File.WriteAllText(Path.Combine(work, "CLAUDE.md"), Sample);
        File.WriteAllText(Path.Combine(work, ".claude", "CLAUDE.md"), "# Local\n");
        File.WriteAllText(Path.Combine(memory, "b.md"), "# B\n");
        File.WriteAllText(Path.Combine(memory, "a.md"), "# A\n");
        File.WriteAllText(Path.Combine(memory, "MEMORY.md"), "- [A](a.md)\n");
        File.WriteAllText(Path.Combine(memory, "notes.txt"), "ignoré");
        var opened = new List<string>();

        using var model = new MemoryViewModel(MemoryScope.ForProject(work, projects), opened.Add);
        model.Refresh();

        Assert.Equal(new[] { "CLAUDE.md", Path.Combine(".claude", "CLAUDE.md"), Localizer.Instance["Memory"] }, model.Nodes.Select(n => n.Title));
        Assert.Equal(new[] { "MEMORY.md", "a.md", "b.md" }, model.Nodes[2].Children.Select(n => n.Title));
        Assert.False(model.CanOpen);

        var part = model.Nodes[0].Children[0].Children[0];
        model.Nodes[0].IsExpanded = true;
        model.Selected = part;
        Assert.True(part.IsExpanded);
        Assert.StartsWith("## Partie A", part.Text);
        model.OpenCommand.Execute(null);
        Assert.Equal(new[] { Path.Combine(work, "CLAUDE.md") }, opened);

        File.WriteAllText(Path.Combine(work, "CLAUDE.local.md"), "# Personnel\n");
        model.Refresh();
        Assert.Equal("CLAUDE.local.md", model.Nodes[2].Title);
        Assert.True(model.Nodes[0].IsExpanded);
        Assert.Equal("Partie A", model.Selected?.Title);
        Assert.NotSame(part, model.Selected);
        Assert.True(model.Selected!.IsSelected);
    }

    [Fact]
    public void ShownModel_ReloadsWhenAFileChanges()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Path, "CLAUDE.md");
        File.WriteAllText(file, "# Avant\n");
        var model = UiThread.Run(() =>
            new MemoryViewModel(MemoryScope.ForUser(temp.Path), _ => { }, TimeSpan.FromMilliseconds(50)) { IsShown = true });
        try
        {
            Assert.Equal("Avant", UiThread.Run(() => model.Nodes[0].Children[0].Title));
            File.WriteAllText(file, "# Après\n");
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (UiThread.Run(() => model.Nodes[0].Children[0].Title) != "Après" && DateTime.UtcNow < deadline)
                Thread.Sleep(20);
            Assert.Equal("Après", UiThread.Run(() => model.Nodes[0].Children[0].Title));
        }
        finally
        {
            UiThread.Run(model.Dispose);
        }
    }

    [Fact]
    public void Panel_RendersDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "memory_dark.png");
        File.WriteAllText(Path.Combine(temp.Path, "CLAUDE.md"), Sample);
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                using var model = new MemoryViewModel(MemoryScope.ForUser(temp.Path), _ => { });
                var panel = new MemoryPanel();
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                Assert.Equal(Visibility.Visible, panel.NoSessionText.Visibility);

                panel.Model = model;
                Assert.True(model.IsShown);
                model.Selected = model.Nodes[0].Children[0];
                Assert.True(model.Nodes[0].IsExpanded);
                var bitmap = UiThread.Render(host, 420, 560, png);

                Assert.Equal(Visibility.Collapsed, panel.NoSessionText.Visibility);
                Assert.Equal(Visibility.Collapsed, panel.EmptyText.Visibility);
                Assert.Equal(Visibility.Visible, panel.DetailText.Visibility);
                Assert.StartsWith("# Titre", panel.DetailText.Text);
                Assert.Equal("Ouvrir le fichier", panel.OpenButton.Content);
                Assert.True(panel.OpenButton.IsEnabled);
                Assert.True(UiThread.Luminance(bitmap, 415, 555) < 80, "le fond doit être sombre");

                panel.Model = null;
                Assert.False(model.IsShown);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
