using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.Diff;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Settings;
using HAICtor.Panels;
using HAICtor.Theming;

namespace HAICtor.Tests;

public sealed class DiffTests
{
    private const string ModifiedDiff =
        "diff --git a/src/app.cs b/src/app.cs\n"
        + "index 1111111..2222222 100644\n"
        + "--- a/src/app.cs\n"
        + "+++ b/src/app.cs\n"
        + "@@ -1,4 +1,5 @@\n"
        + " using System;\n"
        + "-int a = 1;\n"
        + "+int a = 2;\n"
        + "+int b = 3;\n"
        + "\n"
        + " end\n"
        + "@@ -20,2 +21,2 @@ class App\n"
        + " last\n"
        + "-old\n"
        + "\\ No newline at end of file\n"
        + "+new\n"
        + "\\ No newline at end of file\n";

    private const string VariousDiff =
        "diff --git a/added.txt b/added.txt\n"
        + "new file mode 100644\n"
        + "index 0000000..3333333\n"
        + "--- /dev/null\n"
        + "+++ b/added.txt\n"
        + "@@ -0,0 +1 @@\n"
        + "+hello\n"
        + "diff --git a/gone.txt b/gone.txt\n"
        + "deleted file mode 100644\n"
        + "index 4444444..0000000\n"
        + "--- a/gone.txt\n"
        + "+++ /dev/null\n"
        + "@@ -1,2 +0,0 @@\n"
        + "-one\n"
        + "-two\n"
        + "diff --git a/old name.txt b/new name.txt\n"
        + "similarity index 100%\n"
        + "rename from old name.txt\n"
        + "rename to new name.txt\n"
        + "diff --git a/logo.png b/logo.png\n"
        + "index 5555555..6666666 100644\n"
        + "Binary files a/logo.png and b/logo.png differ\n"
        + "diff --git \"a/caf\\303\\251 \\\"x\\\".txt\" \"b/caf\\303\\251 \\\"x\\\".txt\"\n"
        + "index 7777777..8888888 100644\n"
        + "--- \"a/caf\\303\\251 \\\"x\\\".txt\"\n"
        + "+++ \"b/caf\\303\\251 \\\"x\\\".txt\"\n"
        + "@@ -1 +1 @@\n"
        + "-a\n"
        + "+b\n";

    [Fact]
    public void Parser_NumbersLinesOfEachHunk()
    {
        var file = Assert.Single(UnifiedDiffParser.Parse(ModifiedDiff));

        Assert.Equal("src/app.cs", file.Path);
        Assert.Equal(FileChangeKind.Modified, file.Change);
        Assert.Equal(3, file.AddedCount);
        Assert.Equal(2, file.RemovedCount);
        var lines = file.Lines;
        Assert.Equal(13, lines.Count);
        Assert.Equal(new DiffLine(DiffLineKind.Context, "using System;", 1, 1), lines[1]);
        Assert.Equal(new DiffLine(DiffLineKind.Removed, "int a = 1;", 2), lines[2]);
        Assert.Equal(new DiffLine(DiffLineKind.Added, "int b = 3;", null, 3), lines[4]);
        Assert.Equal(new DiffLine(DiffLineKind.Context, "", 3, 4), lines[5]);
        Assert.Equal(new DiffLine(DiffLineKind.Context, "end", 4, 5), lines[6]);
        Assert.Equal(DiffLineKind.Hunk, lines[7].Kind);
        Assert.Equal(new DiffLine(DiffLineKind.Removed, "old", 21), lines[9]);
        Assert.Equal(new DiffLine(DiffLineKind.Note, "No newline at end of file"), lines[10]);
        Assert.Equal(new DiffLine(DiffLineKind.Added, "new", null, 22), lines[11]);
        Assert.Equal(DiffLineKind.Note, lines[12].Kind);
    }

    [Fact]
    public void Parser_ReadsAddedDeletedRenamedBinaryAndQuotedFiles()
    {
        var files = UnifiedDiffParser.Parse(VariousDiff);

        Assert.Equal(5, files.Count);
        Assert.Equal(("added.txt", FileChangeKind.Added, 1), (files[0].Path, files[0].Change, files[0].AddedCount));
        Assert.Equal(("gone.txt", FileChangeKind.Deleted, 2), (files[1].Path, files[1].Change, files[1].RemovedCount));
        Assert.Equal(("new name.txt", FileChangeKind.Renamed, "old name.txt"), (files[2].Path, files[2].Change, files[2].OldPath));
        Assert.Empty(files[2].Lines);
        Assert.Equal(("logo.png", FileChangeKind.Modified, DiffBody.Binary), (files[3].Path, files[3].Change, files[3].Body));
        Assert.Equal("café \"x\".txt", files[4].Path);
        Assert.Equal(3, files[4].Lines.Count);
    }

    [Fact]
    public void Comments_AreFormattedOneLinePerCommentSortedByFileAndLine()
    {
        var store = new DiffCommentStore();
        var lines = UnifiedDiffParser.Parse(ModifiedDiff)[0].Lines;
        store.Set(DiffCommentKey.Of("src/b.cs", lines[4])!, "Pourquoi 3 ?");
        store.Set(DiffCommentKey.Of("src/app.cs", lines[6])!, "Garder\r\n  cette ligne");
        store.Set(DiffCommentKey.Of("src/app.cs", lines[2])!, "Valeur d'origine");
        store.Set(DiffCommentKey.Of("src/app.cs", lines[1])!, "  ");

        Assert.Null(DiffCommentKey.Of("src/app.cs", lines[0]));
        Assert.Equal(3, store.Count);
        Assert.Equal("src/app.cs:2 Valeur d'origine\nsrc/app.cs:5 Garder cette ligne\nsrc/b.cs:3 Pourquoi 3 ?", store.Format());
    }

    [Fact]
    public void UntrackedFile_IsReadAsAddedLines()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Combine(temp.Path, "notes.txt"), "\uFEFFun\r\ndeux\n");
        File.WriteAllBytes(Path.Combine(temp.Path, "data.bin"), [1, 0, 2]);

        var text = GitChangesReader.ReadUntracked(temp.Path, "notes.txt");
        var binary = GitChangesReader.ReadUntracked(temp.Path, "data.bin");

        Assert.Equal(FileChangeKind.Untracked, text.Change);
        Assert.Equal(
            new[] { new DiffLine(DiffLineKind.Hunk, "@@ -0,0 +1,2 @@"), new DiffLine(DiffLineKind.Added, "un", null, 1), new DiffLine(DiffLineKind.Added, "deux", null, 2) },
            text.Lines);
        Assert.Equal(DiffBody.Binary, binary.Body);
    }

    [Fact]
    public void UntrackedFile_IsReadAgainOnlyWhenItChanges()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Path, "notes.txt");
        File.WriteAllText(file, "un\n");
        var reader = GitChangesReader.CreateDefault();

        var first = reader.ReadUntrackedCached(temp.Path, "notes.txt");
        var again = reader.ReadUntrackedCached(temp.Path, "notes.txt");
        File.WriteAllText(file, "un\ndeux\n");
        var changed = reader.ReadUntrackedCached(temp.Path, "notes.txt");

        Assert.Same(first, again);
        Assert.NotSame(first, changed);
        Assert.Equal(2, changed.Lines.Count(line => line.Kind == DiffLineKind.Added));
    }

    [Fact]
    public async Task Reader_ReadsChangesOfARealRepository()
    {
        var locator = ExecutableLocator.FromRegistry();
        if (locator.Find("git") is not { } git)
            return;
        using var temp = new GitTempDirectory();
        var repo = Path.Combine(temp.Path, "depot");
        var outside = Path.Combine(temp.Path, "hors depot");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        Directory.CreateDirectory(outside);
        var runner = new ProcessRunner();
        async Task Git(string arguments)
        {
            var result = await runner.RunAsync(locator.Request(git, $"-C \"{repo}\" -c user.name=Test -c user.email=test@example.invalid {arguments}", TimeSpan.FromSeconds(30)));
            Assert.True(result.Succeeded, result.Output);
        }
        await Git("init -q");
        await Git("config core.autocrlf false");
        File.WriteAllText(Path.Combine(repo, "src", "app.txt"), "un\ndeux\ntrois\n");
        File.WriteAllText(Path.Combine(repo, "gone.txt"), "x\n");
        await Git("add -A");
        await Git("commit -q -m init");
        File.WriteAllText(Path.Combine(repo, "src", "app.txt"), "un\n2\ntrois\n");
        File.Delete(Path.Combine(repo, "gone.txt"));
        File.WriteAllText(Path.Combine(repo, "src", "nouveau é.txt"), "a\nb\n");
        var reader = new GitChangesReader(runner, locator);

        var result = await reader.ReadAsync(repo);
        var sub = await reader.ReadAsync(Path.Combine(repo, "src"));
        var notRepository = await reader.ReadAsync(outside);
        var missing = await reader.ReadAsync(Path.Combine(temp.Path, "absent"));

        Assert.Equal(ChangesState.Changed, result.State);
        Assert.Equal(new[] { "gone.txt", "src/app.txt", "src/nouveau é.txt" }, result.Files.Select(f => f.Path));
        Assert.Equal(FileChangeKind.Deleted, result.Files[0].Change);
        var app = result.Files[1];
        Assert.Contains(new DiffLine(DiffLineKind.Removed, "deux", 2), app.Lines);
        Assert.Contains(new DiffLine(DiffLineKind.Added, "2", null, 2), app.Lines);
        Assert.Equal(FileChangeKind.Untracked, result.Files[2].Change);
        Assert.Equal(new[] { "app.txt", "nouveau é.txt" }, sub.Files.Select(f => f.Path));
        Assert.Equal(ChangesState.NotRepository, notRepository.State);
        Assert.Equal(ChangesState.NoFolder, missing.State);
    }

    [Fact]
    public async Task ViewModel_SendsCommentsToTheTerminalThenClearsThem()
    {
        using var temp = new TempDirectory();
        var sent = new List<string>();
        using var model = new DiffViewModel(temp.Path, text =>
        {
            sent.Add(text);
            return Task.CompletedTask;
        }, FakeReader(ModifiedDiff));

        await model.RefreshAsync();
        var file = Assert.Single(model.Files);
        Assert.Same(file, model.SelectedFile);
        Assert.Equal(ChangesState.Changed, model.State);
        Assert.False(model.CanSend);
        file.Lines[0].EditCommand.Execute(null);
        Assert.False(file.Lines[0].IsEditing);
        file.Lines[3].EditCommand.Execute(null);
        Assert.True(file.Lines[3].ShowsComment);
        file.Lines[3].Comment = "Pourquoi 2 ?";
        file.Lines[9].Comment = "À garder";
        Assert.Equal(2, model.CommentCount);

        await model.RefreshAsync();
        Assert.Same(file, model.Files[0]);
        await model.SendCommentsAsync();

        Assert.Equal(new[] { "src/app.cs:2 Pourquoi 2 ?\nsrc/app.cs:21 À garder" }, sent);
        Assert.Equal(0, model.CommentCount);
        Assert.Equal("", file.Lines[3].Comment);
        Assert.False(file.Lines[9].HasComment);
    }

    [Fact]
    public void Panel_RendersDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "diff_dark.png");
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                using var model = new DiffViewModel(temp.Path, _ => Task.CompletedTask, FakeReader(ModifiedDiff + VariousDiff));
                var panel = new DiffPanel();
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                Assert.Equal(Visibility.Visible, panel.NoSessionText.Visibility);

                panel.Model = model;
                Assert.True(model.IsShown);
                model.SelectedFile = model.Files.Single(f => f.Path == "src/app.cs");
                model.SelectedFile.Lines[3].Comment = "Pourquoi 2 ?";
                var bitmap = UiThread.Render(host, 460, 640, png);

                Assert.Equal(Visibility.Collapsed, panel.NoSessionText.Visibility);
                Assert.Equal(6, panel.FilesList.Items.Count);
                Assert.True(UiThread.Luminance(bitmap, 455, 635) < 80, "le fond doit être sombre");
                panel.Model = null;
                Assert.False(model.IsShown);
                Assert.Equal(Visibility.Visible, panel.NoSessionText.Visibility);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    /// <summary>Lecteur dont git est factice : dépôt avec un commit, diff préparé, aucun fichier non suivi.</summary>
    internal static GitChangesReader FakeReader(string diff)
    {
        var runner = new FakeProcessRunner(request => request.Arguments switch
        {
            var a when a.Contains("--is-inside-work-tree") => (0, "true\n"),
            var a when a.Contains("ls-files") => (0, ""),
            var a when a.Contains(" diff ") => (0, diff),
            _ => (0, ""),
        });
        return new GitChangesReader(runner, new ExecutableLocator(() => @"C:\bin", path => path == @"C:\bin\git.exe"));
    }

    /// <summary>Dossier temporaire d'un dépôt : les objets de git, en lecture seule, sont rendus supprimables.</summary>
    private sealed class GitTempDirectory : IDisposable
    {
        private readonly TempDirectory _inner = new();

        public string Path => _inner.Path;

        public void Dispose()
        {
            foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            _inner.Dispose();
        }
    }
}
