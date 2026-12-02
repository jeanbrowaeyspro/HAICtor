using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diff;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Localization;
using HAICtor.Core.Markdown;
using HAICtor.Core.Preview;
using HAICtor.Core.Settings;
using HAICtor.Panels;
using HAICtor.Theming;

namespace HAICtor.Tests;

public sealed class PreviewTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Diff git de doc.md : "ancien" devient "nouveau" + "ajout", "supprimé fin" disparaît.</summary>
    private const string DocDiff =
        "diff --git a/doc.md b/doc.md\n"
        + "index 1111111..2222222 100644\n"
        + "--- a/doc.md\n"
        + "+++ b/doc.md\n"
        + "@@ -1,4 +1,4 @@\n"
        + " # Titre\n"
        + "-ancien\n"
        + "+nouveau\n"
        + "+ajout\n"
        + " fin\n"
        + "-supprimé fin\n";

    private static FileDiff DocChanges() => new("doc.md", FileChangeKind.Modified,
    [
        new DiffLine(DiffLineKind.Hunk, "@@ -1,4 +1,4 @@"),
        new DiffLine(DiffLineKind.Context, "# Titre", 1, 1),
        new DiffLine(DiffLineKind.Removed, "ancien", 2),
        new DiffLine(DiffLineKind.Added, "nouveau", null, 2),
        new DiffLine(DiffLineKind.Added, "ajout", null, 3),
        new DiffLine(DiffLineKind.Context, "fin", 3, 4),
        new DiffLine(DiffLineKind.Removed, "supprimé fin", 4),
    ]);

    [Fact]
    public void Parser_gives_the_lines_of_each_block()
    {
        const string text = "# Titre\n\npara1\nsuite\n\n- a\n- b\n\n```mermaid\ngraph TD\n```\nTitre\n===\n";

        var spans = MarkdownParser.ParseWithSpans(text);

        Assert.Equal(MarkdownParser.Parse(text).Count, spans.Count);
        Assert.Equal((0, 0), (spans[0].FirstLine, spans[0].LastLine));
        Assert.IsType<MarkdownParagraph>(spans[1].Block);
        Assert.Equal((2, 3), (spans[1].FirstLine, spans[1].LastLine));
        Assert.IsType<MarkdownList>(spans[2].Block);
        Assert.Equal(5, spans[2].FirstLine);
        Assert.InRange(spans[2].LastLine, 6, 7);
        Assert.Equal((8, 10), (spans[3].FirstLine, spans[3].LastLine));
        Assert.IsType<MarkdownHeading>(spans[4].Block);
        Assert.Equal((11, 12), (spans[4].FirstLine, spans[4].LastLine));
    }

    [Fact]
    public void Changes_place_added_and_removed_lines_in_the_current_text()
    {
        var changes = MarkdownChanges.From(DocChanges());

        Assert.NotNull(changes);
        Assert.Equal([1, 2], changes.Added.Order());
        Assert.Equal(["ancien"], changes.Removed[1]);
        Assert.Equal(["supprimé fin"], changes.Removed[4]);
        Assert.Equal((2, 2), (changes.AddedCount, changes.RemovedCount));

        Assert.Null(MarkdownChanges.From(null));
        Assert.Null(MarkdownChanges.From(new FileDiff("n.md", FileChangeKind.Untracked, [new DiffLine(DiffLineKind.Added, "x", null, 1)])));
        Assert.Null(MarkdownChanges.From(new FileDiff("b.md", FileChangeKind.Modified, [], DiffBody.Binary)));
    }

    [Fact]
    public void Markdown_page_marks_changes_draws_mermaid_and_escapes_everything()
    {
        var page = MarkdownHtml.Page("# Titre\nnouveau\najout\nfin\n", PreviewTheme.Light, MarkdownChanges.From(DocChanges()), "https://h/", "https://a/mermaid.js");

        var removed = page.IndexOf("<div class=\"removed\"><p>ancien</p></div>", StringComparison.Ordinal);
        var changed = page.IndexOf("<div class=\"changed\"><p>nouveau", StringComparison.Ordinal);
        Assert.True(removed > 0 && changed > removed, page);
        Assert.True(page.IndexOf("supprim", StringComparison.Ordinal) > page.IndexOf("fin</p>", StringComparison.Ordinal));
        Assert.Contains("<base href=\"https://h/\">", page);
        Assert.DoesNotContain("<script", page);
        Assert.DoesNotContain("class=\"changed\"", MarkdownHtml.Page("# Titre\nnouveau\n", PreviewTheme.Light, null, null, ""));

        var diagram = MarkdownHtml.Page("```mermaid\ngraph TD; A-->B\n```\n<script>alert(1)</script> [x](javascript:alert(1)) [y](docs/a.md)\n",
            PreviewTheme.Light with { Dark = true }, null, null, "https://a/mermaid.js");
        Assert.Contains("<pre class=\"mermaid\">graph TD; A--&gt;B</pre>", diagram);
        Assert.Contains("<script src=\"https://a/mermaid.js\">", diagram);
        Assert.Contains("theme:'dark'", diagram);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", diagram);
        Assert.DoesNotContain("javascript:", diagram);
        Assert.Contains("<a href=\"docs/a.md\">y</a>", diagram);

        Assert.Null(MarkdownHtml.SafeUrl("javascript:alert(1)"));
        Assert.Null(MarkdownHtml.SafeUrl("C:/Windows/x.txt"));
        Assert.Equal("https://x.fr/a?b=c:d", MarkdownHtml.SafeUrl(" https://x.fr/a?b=c:d "));
        Assert.Equal("#ancre", MarkdownHtml.SafeUrl("#ancre"));
        Assert.Equal("../a:b.md", MarkdownHtml.SafeUrl("../a:b.md"));
    }

    [Fact]
    public void Csv_guesses_the_separator_and_reads_quoted_fields()
    {
        var table = CsvTable.Parse("a;;c\n1;\"x;y\";3\n4;\"dit \"\"oui\"\"\";\"ligne\nsuite\"\n5\n");

        Assert.Equal(["a", "2", "c"], table.Header);
        Assert.Equal(3, table.TotalRows);
        Assert.Equal(["1", "x;y", "3"], table.Rows[0]);
        Assert.Equal(["4", "dit \"oui\"", "ligne\nsuite"], table.Rows[1]);
        Assert.Equal(["5", "", ""], table.Rows[2]);
        Assert.Equal(',', CsvTable.Separator("a,b;c,d\n"));
        Assert.Equal('\t', CsvTable.Separator("a\tb\n"));
        Assert.Equal(',', CsvTable.Separator("\"a;b\"\n"));
        Assert.Empty(CsvTable.Parse("").Header);
    }

    [Fact]
    public void Kinds_follow_the_extension()
    {
        Assert.Equal(PreviewKind.Markdown, PreviewKinds.Of(@"C:\p\CDC.MD"));
        Assert.Equal(PreviewKind.Csv, PreviewKinds.Of("x.tsv"));
        Assert.Equal(PreviewKind.Image, PreviewKinds.Of("p.PNG"));
        Assert.Equal(PreviewKind.Pdf, PreviewKinds.Of("d.pdf"));
        Assert.Equal(PreviewKind.Html, PreviewKinds.Of("r.htm"));
        Assert.Equal(PreviewKind.None, PreviewKinds.Of("a.exe"));
        Assert.Equal(PreviewKind.Text, PreviewKinds.Of("Program.cs"));
        Assert.Equal(PreviewKind.Text, PreviewKinds.Of("Makefile"));
        Assert.True(PreviewKinds.IsRich("a.md"));
        Assert.False(PreviewKinds.IsRich("a.cs"));
    }

    [Fact]
    public void Model_lists_filters_previews_and_follows_the_files()
    {
        using var temp = new TempDirectory();
        var project = CreateProject(temp.Path);
        var outside = Path.Combine(temp.Path, "hors.txt");
        File.WriteAllText(outside, "dehors");
        var opened = new List<string>();

        UiThread.Run(() =>
        {
            using var model = new FilesViewModel(project, opened.Add, new ProjectFileIndex(NoGit()), DiffTests.FakeReader(DocDiff), TimeSpan.FromMilliseconds(50));
            model.IsShown = true;
            PumpUntil(() => model.Files.Count == 6 && !model.IsBusy);

            Assert.Equal("doc.md", model.Files[0].RelativePath);
            Assert.True(model.Files[0].IsChanged);
            Assert.Equal("page.html", model.Files.Single(f => f.Name == "page.html").Name);
            Assert.Equal("web", model.Files.Single(f => f.Name == "page.html").Folder);
            Assert.False(model.HasPreview);

            model.Filter = "CSV";
            Assert.Equal("data.csv", Assert.Single(model.Files).RelativePath);
            model.SelectedFile = model.Files[0];
            PumpUntil(() => model.Preview?.Table is not null);
            Assert.Equal(["nom", "valeur"], model.Preview!.Table!.Header);

            model.Filter = "";
            model.SelectedFile = model.Files.Single(f => f.Name == "blob.xyz");
            PumpUntil(() => model.Preview?.Title == "blob.xyz");
            Assert.Equal(PreviewKind.None, model.Preview!.Kind);
            Assert.Equal("No preview for this file.", model.Preview.Message);

            model.SelectedFile = model.Files[0];
            PumpUntil(() => model.Preview?.Title == "doc.md");
            Assert.True(model.HasChanges);
            Assert.Equal("+2 -2", model.ChangesSummary);
            model.OpenExternalCommand.Execute(null);
            Assert.Equal([Path.Combine(project, "doc.md")], opened);

            // Fichier modifié pendant qu'il est affiché : l'aperçu se relit.
            File.WriteAllText(Path.Combine(project, "doc.md"), "# Titre\nnouveau\najout\nfin\nencore\n");
            PumpUntil(() => model.Preview!.Text.Contains("encore", StringComparison.Ordinal));

            // Fichier hors du dossier de la session : montré seul.
            model.Open(outside);
            PumpUntil(() => model.Preview?.Title == "hors.txt");
            Assert.Null(model.SelectedFile);
            Assert.Equal("dehors", model.Preview!.Text);

            model.Open(Path.Combine(project, "notes.txt"));
            PumpUntil(() => model.Preview?.Title == "notes.txt");
            Assert.Equal("notes.txt", model.SelectedFile?.RelativePath);
        });
    }

    [Fact]
    public void Panel_renders_dark_and_french_without_a_browser()
    {
        using var temp = new TempDirectory();
        var project = CreateProject(temp.Path);
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                using var model = new FilesViewModel(project, _ => { }, new ProjectFileIndex(NoGit()), DiffTests.FakeReader(DocDiff));
                var panel = new FilesPanel();
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                Assert.Equal(Visibility.Visible, panel.NoSessionText.Visibility);

                panel.Model = model;
                PumpUntil(() => model.Files.Count == 6 && !model.IsBusy);
                model.SelectedFile = model.Files.Single(f => f.Name == "data.csv");
                PumpUntil(() => model.Preview?.Table is not null);
                var bitmap = UiThread.Render(host, 520, 640, Path.Combine(captures, "files_csv_dark.png"));

                Assert.Equal(Visibility.Visible, panel.TableView.Visibility);
                Assert.Equal(2, panel.Table.Items.Count);
                Assert.Equal("2 lignes", panel.TableNote.Text);
                Assert.True(UiThread.Luminance(bitmap, 515, 635) < 80, "le fond doit être sombre");
                Assert.Contains("Actualiser", SubagentsPanelRenderTests.VisibleTexts(host));

                model.SelectedFile = model.Files.Single(f => f.Name == "image.png");
                PumpUntil(() => model.Preview?.Title == "image.png");
                UiThread.Render(host, 520, 640, Path.Combine(captures, "files_image_dark.png"));
                Assert.Equal(Visibility.Visible, panel.ImageView.Visibility);
                Assert.NotNull(panel.Picture.Source);

                // Markdown hors écran : aucun navigateur n'est créé.
                model.SelectedFile = model.Files.Single(f => f.Name == "doc.md");
                PumpUntil(() => model.Preview?.Title == "doc.md");
                UiThread.Render(host, 520, 640);
                Assert.Equal(Visibility.Visible, panel.BrowserHost.Visibility);
                Assert.Null(panel.BrowserHost.Child);
                Assert.Equal(Visibility.Visible, panel.ChangesBox.Visibility);

                model.SelectedFile = model.Files.Single(f => f.Name == "notes.txt");
                PumpUntil(() => model.Preview?.Title == "notes.txt");
                Assert.Equal(Visibility.Visible, panel.TextView.Visibility);
                Assert.Equal("une note\n", panel.TextView.Text);
                Assert.Equal(Visibility.Collapsed, panel.ChangesBox.Visibility);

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

    /// <summary>Projet de six fichiers : Markdown modifié, CSV, image, texte, page HTML, binaire inconnu.</summary>
    private static string CreateProject(string root)
    {
        var project = Path.Combine(root, "projet");
        Directory.CreateDirectory(Path.Combine(project, "web"));
        File.WriteAllText(Path.Combine(project, "doc.md"), "# Titre\nnouveau\najout\nfin\n");
        File.WriteAllText(Path.Combine(project, "data.csv"), "nom;valeur\nvitesse;12,5\nlongueur;\"3;4\"\n");
        File.WriteAllText(Path.Combine(project, "notes.txt"), "une note\n");
        File.WriteAllText(Path.Combine(project, "web", "page.html"), "<html><body>page</body></html>");
        File.WriteAllBytes(Path.Combine(project, "blob.xyz"), [1, 0, 2, 0, 3]);
        UiThread.Run(() =>
        {
            var pixels = Enumerable.Repeat((byte)0x80, 16 * 16 * 4).ToArray();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4)));
            using var stream = File.Create(Path.Combine(project, "image.png"));
            encoder.Save(stream);
        });
        return project;
    }

    private static GitProcess NoGit() =>
        new(new FakeProcessRunner(_ => (1, "")), new ExecutableLocator(() => @"C:\vide", _ => false));

    /// <summary>Traite la file du fil d'interface jusqu'à ce que la condition soit vraie.</summary>
    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(20);
        }
        Assert.True(condition(), "Condition non atteinte dans le délai.");
    }
}
