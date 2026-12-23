using System.Windows;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Prerequisites;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Exécuteur factice : réponses préparées selon la commande, rien n'est jamais lancé.</summary>
internal sealed class FakeProcessRunner(Func<ProcessRequest, (int? Code, string Output)> respond) : IProcessRunner
{
    public List<ProcessRequest> Requests { get; } = [];

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? onLine = null, CancellationToken cancellation = default)
    {
        lock (Requests)
            Requests.Add(request);
        var (code, output) = respond(request);
        foreach (var line in output.Split('\n'))
            onLine?.Invoke(line);
        return Task.FromResult(new ProcessResult(code, output));
    }
}

public sealed class PrerequisitesTests
{
    private const string GitListFr = "   - \r   \\ \rNom ID      Version  Disponible Source\r\n"
                                     + "--------------------------------------\r\n"
                                     + "Git Git.Git 2.55.0.5 2.56.0.4   winget\r\n";

    private const string GhListEn = "Name       Id         Version Source\n"
                                    + "-----------------------------------\n"
                                    + "GitHub CLI GitHub.cli 2.104.0 winget\n";

    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\bin\git.exe",
        @"C:\bin\gh.exe",
        @"C:\Apps\python.exe",
        @"C:\Apps\winget.exe",
        @"C:\Home\.local\bin\claude.exe",
    };

    private static ExecutableLocator Locator() => new(() => @"C:\bin;C:\Apps", Files.Contains);

    private static PrerequisiteDefinition Definition(string name, string id, string command, params string[] locations) =>
        new() { Name = name, WingetId = id, VersionCommand = command, Locations = [.. locations], RoleEn = "Role", RoleFr = "Rôle" };

    private static List<PrerequisiteDefinition> Definitions() =>
    [
        new()
        {
            Name = "Claude Code", WingetId = "Anthropic.ClaudeCode", VersionCommand = "claude --version",
            Locations = [@"C:\Home\.local\bin\claude.exe"],
            LatestVersionUrl = "https://example.invalid/latest", UpdateCommand = "claude update",
        },
        Definition("Git", "Git.Git", "git --version"),
        Definition("Python", "Python.Python.3.14", "python --version", @"C:\Python314\python.exe"),
        Definition("GitHub CLI", "GitHub.cli", "gh --version"),
    ];

    /// <summary>Sorties réelles relevées sur un poste : versions, alias python du Store, winget list / show.</summary>
    private static (int? Code, string Output) Respond(ProcessRequest request) => (Path.GetFileName(request.FileName), request.Arguments) switch
    {
        ("claude.exe", "--version") => (0, "2.1.260 (Claude Code)\n"),
        ("git.exe", "--version") => (0, "git version 2.55.0.windows.1\n"),
        ("python.exe", _) => (9009, "Python est introuvable. Exécutez sans arguments pour installer depuis le Microsoft Store.\n"),
        ("gh.exe", _) => (0, "gh version 2.104.0 (2026-10-01)\nhttps://github.com/cli/cli/releases/tag/v2.104.0\n"),
        ("winget.exe", var a) when a.StartsWith("list --id Git.Git ") => (0, GitListFr),
        ("winget.exe", var a) when a.StartsWith("list --id GitHub.cli ") => (0, GhListEn),
        ("winget.exe", var a) when a.StartsWith("list ") => (-1978335212, "Aucun package installé ne correspond aux critères saisis.\n"),
        ("winget.exe", var a) when a.StartsWith("show --id Python.Python.3.14 ") => (0, "Trouvé Python 3.14 [Python.Python.3.14]\nVersion : 3.14.10\nPublisher : Python Software Foundation\n"),
        _ => (0, "Installé correctement\n"),
    };

    private static Task<string?> FetchLatest(string url, CancellationToken cancellation) => Task.FromResult<string?>("2.1.323\n");

    [Fact]
    public void Catalog_ShippedFileAndInvalidEntries()
    {
        var shipped = PrerequisiteCatalog.Load(PrerequisiteCatalog.DefaultPath);
        Assert.Equal(["Anthropic.ClaudeCode", "Git.Git", "Python.Python.3.14", "OpenJS.NodeJS.LTS", "GitHub.cli", "astral-sh.uv", "", ""],
            shipped.Select(p => p.WingetId));
        var vibe = shipped.Single(p => p.Name == "Mistral Vibe");
        Assert.True(vibe.Optional);
        Assert.Equal("uv tool install --force mistral-vibe", vibe.InstallCommand);
        Assert.Equal(SessionProvider.Mistral, vibe.UsedBySessionsOf);
        Assert.Equal(SessionProvider.Codex, shipped.Single(p => p.Name == "Codex").UsedBySessionsOf);
        Assert.Equal("3.2.2", PrerequisiteDetector.LatestFrom("""{"info":{"classifiers":["Python :: 3.12"],"version":"3.2.2"}}""", vibe.LatestVersionJsonPath));
        Assert.All(shipped, p => Assert.False(string.IsNullOrWhiteSpace(p.RoleFr)));
        Assert.Equal("claude update", shipped[0].UpdateCommand);

        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "prerequisites.json");
        File.WriteAllText(path, """
            { "prerequisites": [
              { "name": "Bon", "winget_id": "Editeur.Outil", "version_command": "outil --version" },
              { "name": "", "winget_id": "Sans.Nom", "version_command": "x --version" },
              { "name": "Injection", "winget_id": "A & calc", "version_command": "x --version" },
              { "name": "Sans détection", "winget_id": "Editeur.Autre" }
            ] }
            """);
        Assert.Equal(["Bon"], PrerequisiteCatalog.Load(path).Select(p => p.Name));
        Assert.Empty(PrerequisiteCatalog.Load(Path.Combine(temp.Path, "absent.json")));
    }

    [Theory]
    [InlineData("git version 2.56.0.windows.1", "2.56.0")]
    [InlineData("Python 3.14.10", "3.14.10")]
    [InlineData("v26.13.1", "26.13.1")]
    [InlineData("2.1.260 (Claude Code)", "2.1.260")]
    [InlineData("Python est introuvable.", null)]
    public void Version_ParsedFromToolOutput(string output, string? expected) => Assert.Equal(expected, VersionText.Parse(output));

    [Fact]
    public void Version_ComparedOnCommonNumbers()
    {
        Assert.Equal(0, VersionText.Compare("2.56.0.4", "2.56.0"));
        Assert.True(VersionText.Compare("2.1.323", "2.1.260") > 0);
        Assert.True(VersionText.Compare("2.9.0", "2.10.0") < 0);
    }

    [Fact]
    public void Winget_CommandsAndOutputs()
    {
        Assert.Equal("install --id Git.Git --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            WingetCommand.InstallArguments("Git.Git"));
        Assert.Equal("upgrade --id Git.Git --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            WingetCommand.UpgradeArguments("Git.Git"));
        Assert.Throws<ArgumentException>(() => WingetCommand.InstallArguments("Git.Git & calc"));

        Assert.Equal(("2.55.0.5", "2.56.0.4"), WingetCommand.ParseList(GitListFr, "Git.Git"));
        Assert.Equal(("2.104.0", (string?)null), WingetCommand.ParseList(GhListEn, "GitHub.cli"));
        Assert.Null(WingetCommand.ParseList("Aucun package installé ne correspond aux critères saisis.", "Git.Git"));
        Assert.Equal("3.14.10", WingetCommand.ParseShowVersion("   - \rTrouvé Python 3.14\nVersion : 3.14.10\n"));
    }

    [Theory]
    [InlineData("  - \r  \\ ", PrerequisitesViewModel.LineKind.Ignored)]
    [InlineData("  ██████▒▒▒▒  45 MB / 60 MB", PrerequisitesViewModel.LineKind.Progress)]
    [InlineData("Installé correctement", PrerequisitesViewModel.LineKind.Text)]
    public void WingetLine_Classified(string raw, PrerequisitesViewModel.LineKind kind) =>
        Assert.Equal(kind, PrerequisitesViewModel.ClassifyLine(raw).Kind);

    [Theory]
    [InlineData("  ██████▒▒▒▒  45 MB / 60 MB", 0.75)]
    [InlineData("  ████▒▒▒▒  512 Ko / 2,0 Mo", 0.25)]
    [InlineData("  ██████████▒▒▒▒▒▒▒▒▒▒  42%", 0.42)]
    [InlineData("  ██████████  100 %", 1.0)]
    [InlineData("  ██████▒▒▒▒", null)]
    public void WingetLine_ProgressFraction(string line, double? expected) =>
        Assert.Equal(expected, InstallProgress.ParseFraction(line));

    [Theory]
    [InlineData(0, 1, 0.42, "42 %")]
    [InlineData(1, 4, 0.5, "37 %")]
    [InlineData(1, 4, null, "2/4")]
    [InlineData(4, 4, null, "4/4")]
    public void Install_TitleSuffix(int done, int total, double? fraction, string expected) =>
        Assert.Equal(expected, InstallProgress.TitleSuffix(done, total, fraction));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ClaudeCode_IsNotRequired_WhenAnotherAgentIsInstalled(bool codexInstalled, bool claudeRequired)
    {
        var agents = PrerequisiteCatalog.Load(PrerequisiteCatalog.DefaultPath).Where(p => p.Agent).ToList();
        Assert.Equal(["Claude Code", "Mistral Vibe", "Codex"], agents.Select(p => p.Name));
        var runner = new FakeProcessRunner(_ => (0, "codex-cli 0.180.0\n"));
        var model = new PrerequisitesViewModel(agents, runner,
            new ExecutableLocator(() => @"C:\Apps", path => codexInstalled && path == @"C:\Apps\codex.exe"), FetchLatest);
        await model.DetectAsync(checkLatest: false);
        Assert.Equal(claudeRequired, model.HasMissing);
        Assert.Equal([claudeRequired, false, false], model.Items.Select(i => i.IsSelected));
    }

    [Fact]
    public async Task Model_DetectsThenInstallsAndUpdatesSelected()
    {
        // Mise à jour de Claude Code en échec, téléchargements de winget avec leurs lignes de progression.
        var runner = new FakeProcessRunner(r => (Path.GetFileName(r.FileName), r.Arguments) switch
        {
            ("claude.exe", "update") => (1, "Erreur\n"),
            ("winget.exe", var a) when a.StartsWith("install") || a.StartsWith("upgrade") =>
                (0, "  ███▒▒▒  30 MB / 60 MB\n  ██████  60 MB / 60 MB\nInstallé correctement\n"),
            _ => Respond(r),
        });
        var model = new PrerequisitesViewModel(Definitions(), runner, Locator(), FetchLatest);
        var titles = new List<string>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PrerequisitesViewModel.WindowTitle))
                titles.Add(model.WindowTitle);
        };
        var finished = 0;
        model.InstallFinished += (_, _) => finished++;

        await model.DetectAsync();

        var (claude, git, python, gh) = (model.Items[0], model.Items[1], model.Items[2], model.Items[3]);
        Assert.Equal((PrerequisiteState.UpdateAvailable, "2.1.260", "2.1.323", UpdateMethod.OwnCommand),
            (claude.State, claude.InstalledVersion, claude.LatestVersion, claude.UpdateMethod));
        Assert.Equal((PrerequisiteState.UpdateAvailable, "2.55.0", "2.56.0.4", UpdateMethod.Winget),
            (git.State, git.InstalledVersion, git.LatestVersion, git.UpdateMethod));
        Assert.Equal((PrerequisiteState.Missing, "3.14.10"), (python.State, python.LatestVersion));
        Assert.Equal(PrerequisiteState.UpToDate, gh.State);
        Assert.Equal([true, true, true, false], model.Items.Select(i => i.IsSelected));
        Assert.True(model.HasMissing);
        Assert.Equal(2, model.UpdateCount);

        runner.Requests.Clear();
        await model.InstallSelectedAsync();

        var actions = runner.Requests
            .Where(r => r.Arguments.StartsWith("install") || r.Arguments.StartsWith("upgrade") || r.Arguments == "update")
            .Select(r => $"{Path.GetFileName(r.FileName)} {r.Arguments.Split(" --silent")[0]}");
        Assert.Equal(["claude.exe update", "winget.exe upgrade --id Git.Git --exact", "winget.exe install --id Python.Python.3.14 --exact"], actions);
        Assert.Contains("Installé correctement", model.Output);
        Assert.False(model.IsBusy);
        Assert.Contains(runner.Requests, r => r.Arguments == "--version");

        Assert.Equal(["Prerequisites - 1/3", "Prerequisites - 2/3", "Prerequisites - 50 %", "Prerequisites - 66 %",
            "Prerequisites - 3/3", "Prerequisites - 83 %", "Prerequisites - 100 %", "Prerequisites"], titles.Distinct());
        Assert.Equal((1, false, "Installation failed: Claude Code."), (finished, model.InstallSucceeded, model.InstallSummary));
    }

    /// <summary>
    /// Python de la liste livrée : par winget s'il le connaît comme installé, sinon par le gestionnaire
    /// d'installation de Python (py.exe des alias d'exécution), sinon à mettre à jour hors HAICtor.
    /// </summary>
    [Theory]
    [InlineData(true, false, UpdateMethod.OwnCommand, "Update available", "py.exe install --update --yes")]
    [InlineData(true, true, UpdateMethod.Winget, "Update available", "winget.exe upgrade --id Python.Python.3.14 --exact")]
    [InlineData(false, false, UpdateMethod.None, "Update outside HAICtor", null)]
    public async Task Python_UpdatedByWingetOrInstallManager(bool installManager, bool knownToWinget, UpdateMethod method, string stateText, string? command)
    {
        var aliases = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Microsoft\WindowsApps");
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(aliases, "python.exe"), @"C:\Apps\winget.exe" };
        if (installManager)
            files.Add(Path.Combine(aliases, "py.exe"));
        const string pythonList = "Name        Id                 Version Available Source\n"
                                  + "--------------------------------------------------------\n"
                                  + "Python 3.14 Python.Python.3.14 3.14.6  3.14.10   winget\n";
        var runner = new FakeProcessRunner(r => (Path.GetFileName(r.FileName), r.Arguments) switch
        {
            ("python.exe", _) => (0, "Python 3.14.6\n"),
            ("winget.exe", var a) when a.StartsWith("list ") && knownToWinget => (0, pythonList),
            _ => Respond(r),
        });
        var python = PrerequisiteCatalog.Load(PrerequisiteCatalog.DefaultPath).Single(p => p.Name == "Python");
        var model = new PrerequisitesViewModel([python], runner, new ExecutableLocator(() => $@"{aliases};C:\Apps", files.Contains), FetchLatest);

        await model.DetectAsync();
        runner.Requests.Clear();
        await model.InstallSelectedAsync();

        var item = model.Items[0];
        Assert.Equal((PrerequisiteState.UpdateAvailable, method, stateText, command is not null),
            (item.State, item.UpdateMethod, item.StateText, item.CanSelect));
        var actions = runner.Requests
            .Where(r => r.Arguments.StartsWith("install") || r.Arguments.StartsWith("upgrade"))
            .Select(r => $"{Path.GetFileName(r.FileName)} {r.Arguments.Split(" --silent")[0]}");
        Assert.Equal(command is null ? [] : [command], actions);
    }

    /// <summary>
    /// Mistral Vibe de la liste livrée, son lanceur supprimé par une mise à jour interrompue : installation incomplète,
    /// cochée d'office et signalée, réparée une fois Vibe libéré ; rien n'est lancé s'il ne peut pas l'être.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("utilisé")]
    public async Task Vibe_IncompleteInstallation_RepairedOnceFreed(string? refusal)
    {
        string Expand(string path) => Environment.ExpandEnvironmentVariables(path);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { Expand(@"%APPDATA%\uv\tools\mistral-vibe\Scripts\vibe.exe"), @"C:\Apps\uv.exe" };
        var held = false;
        var heldDuringInstall = false;
        var runner = new FakeProcessRunner(r =>
        {
            if (Path.GetFileName(r.FileName) != "uv.exe")
                return (0, "vibe 3.2.7\n");
            heldDuringInstall = held;
            files.Add(Expand(@"%USERPROFILE%\.local\bin\vibe.exe"));
            return (0, "Installed 3 executables\n");
        });
        var vibe = PrerequisiteCatalog.Load(PrerequisiteCatalog.DefaultPath).Single(p => p.Name == "Mistral Vibe");
        var model = new PrerequisitesViewModel([vibe], runner, new ExecutableLocator(() => @"C:\Apps", files.Contains),
            (_, _) => Task.FromResult<string?>("""{"info":{"version":"3.2.7"}}"""),
            provider =>
            {
                Assert.Equal(SessionProvider.Mistral, provider);
                held = refusal is null;
                return Task.FromResult(new UpdateClearance(refusal, new Releaser(() => held = false)));
            });

        await model.DetectAsync();
        var item = model.Items[0];
        Assert.Equal((PrerequisiteState.Incomplete, "Incomplete installation", true, 1), (item.State, item.StateText, item.IsSelected, model.UpdateCount));

        await model.InstallSelectedAsync();
        Assert.Equal(refusal is null ? ["tool install --force mistral-vibe"] : [],
            runner.Requests.Where(r => Path.GetFileName(r.FileName) == "uv.exe").Select(r => r.Arguments));
        Assert.Equal((refusal is null, false, refusal is null), (heldDuringInstall, held, model.InstallSucceeded));
        Assert.Equal(refusal is null ? PrerequisiteState.UpToDate : PrerequisiteState.Incomplete, item.State);
        if (refusal is not null)
            Assert.Contains(refusal, model.Output);
    }

    private sealed class Releaser(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    [Fact]
    public async Task UpdateGate_UpdateAndUsesWaitForEachOther()
    {
        var gate = new UpdateGate();
        var use = await gate.EnterAsync();
        Assert.Null(await gate.CloseAsync(TimeSpan.Zero));
        Assert.False(gate.IsClosed);

        var closing = gate.CloseAsync(TimeSpan.FromSeconds(10));
        var waiting = gate.EnterAsync();
        Assert.Null(await gate.CloseAsync(TimeSpan.Zero));
        Assert.False(closing.IsCompleted);
        use.Dispose();
        var update = await closing;
        Assert.NotNull(update);
        Assert.False(waiting.IsCompleted);
        update.Dispose();
        (await waiting.WaitAsync(TimeSpan.FromSeconds(10))).Dispose();
    }

    [Fact]
    public async Task Model_WithoutLatestCheck_OnlyLocalDetection()
    {
        var runner = new FakeProcessRunner(Respond);
        var model = new PrerequisitesViewModel(Definitions(), runner, Locator(), FetchLatest);

        await model.DetectAsync(checkLatest: false);

        Assert.DoesNotContain(runner.Requests, r => Path.GetFileName(r.FileName) == "winget.exe");
        Assert.Equal([PrerequisiteState.Installed, PrerequisiteState.Installed, PrerequisiteState.Missing, PrerequisiteState.Installed],
            model.Items.Select(i => i.State));
        Assert.Equal(0, model.UpdateCount);
    }

    [Fact]
    public async Task Dialog_RendersDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var png = Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path, "prerequisites_dark.png");
        var model = new PrerequisitesViewModel(Definitions(), new FakeProcessRunner(Respond), Locator(), FetchLatest);
        await model.DetectAsync();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var dialog = PrerequisitesDialog.Create(new AppSettings(), new AppPaths(temp.Path), model);
                var content = (FrameworkElement)dialog.Content;
                dialog.Content = null;
                var host = new System.Windows.Controls.Border { Child = content };
                host.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ApplicationBackgroundBrush");
                host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");

                var bitmap = UiThread.Render(host, 740, 620, png);

                Assert.True(UiThread.Luminance(bitmap, 730, 610) < 80, "le fond doit être sombre");
                Assert.Equal(("Prérequis", ResizeMode.CanMinimize, true), (dialog.Title, dialog.ResizeMode, dialog.ShowInTaskbar));
                Assert.Equal("Mise à jour disponible", model.Items[0].StateText);
                dialog.Close();
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
