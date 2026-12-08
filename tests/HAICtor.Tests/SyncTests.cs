using System.Text;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Settings;
using HAICtor.Core.Sync;

namespace HAICtor.Tests;

/// <summary>Dépôt factice : un simple dossier, sans git ni réseau.</summary>
internal sealed class FolderRepository(string directory) : ISyncRepository
{
    public int Publications { get; private set; }

    public RepositoryResult PublishResult { get; set; } = RepositoryResult.Ok;

    public string Directory => directory;

    public Task<RepositoryResult> UpdateAsync(string repository, CancellationToken cancellation = default)
    {
        System.IO.Directory.CreateDirectory(directory);
        return Task.FromResult(RepositoryResult.Ok);
    }

    public Task<RepositoryResult> PublishAsync(string message, CancellationToken cancellation = default)
    {
        Publications++;
        return Task.FromResult(PublishResult);
    }

    public int Discards { get; private set; }

    public Task DiscardAsync(CancellationToken cancellation = default)
    {
        Discards++;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Synchronisation des réglages : sélection des fichiers, filtre des secrets, plan, synchronisation sur des dossiers
/// temporaires, GitHub CLI simulé. Aucun accès réseau : git ne travaille que sur un dépôt local temporaire.
/// </summary>
public sealed class SyncTests
{
    // Jetons de test assemblés à l'exécution : le fichier source ne contient aucun motif de jeton.
    private static readonly string GitHubToken = "gh" + "p_" + new string('a', 18) + "1234567890abcdef1234";
    private static readonly string AnthropicKey = "sk-" + "ant-api03-" + new string('b', 30);

    private static void Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Read(string root, string relative) => File.ReadAllText(Path.Combine(root, relative));

    [Fact]
    public void Selection_KeepsWhitelistOnly()
    {
        using var temp = new TempDirectory();
        foreach (var file in new[]
                 {
                     "CLAUDE.md", "settings.json", ".credentials.json", "settings.local.json", "projects/p/s.jsonl", "todos/t.json",
                     "statsig/s", "shell-snapshots/x.sh", "plugins/cache/x/a.md", "skills/a/SKILL.md", "skills/a/node_modules/m.js",
                     "skills/a/sub/ref.md", "commands/c.md", "agents/r.md", "output-styles/o.md", "rules/x.md",
                 })
            Write(temp.Path, file, "x");

        var keys = ConfigSelection.Enumerate(temp.Path).Select(f => f.Key).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
        [
            "claude/CLAUDE.md", "claude/agents/r.md", "claude/commands/c.md", "claude/output-styles/o.md", "claude/rules/x.md", "claude/settings.json",
            "claude/skills/a/SKILL.md", "claude/skills/a/sub/ref.md",
        ], keys);
        Assert.False(ConfigSelection.IsSyncedKey("claude/projects/p/s.jsonl"));
        Assert.False(ConfigSelection.IsSyncedKey("claude/skills/../.credentials.json"));
        Assert.False(ConfigSelection.IsSyncedKey("README.md"));
        Assert.True(ConfigSelection.IsSyncedKey(ConfigSelection.HaictorSettingsKey));
        Assert.Null(ConfigSelection.KeyOf(temp.Path, Path.Combine(temp.Path, "projects", "p", "s.jsonl")));
    }

    [Fact]
    public void SecretScanner_DetectsTokensAndKeys_WithoutFalseAlarms()
    {
        Assert.True(SecretScanner.IsSecretFileName(@"C:\x\.credentials.json"));
        Assert.True(SecretScanner.IsSecretFileName(".env.local"));
        Assert.True(SecretScanner.IsSecretFileName("server.pem"));
        Assert.True(SecretScanner.ContainsSecret($"export TOKEN={GitHubToken}"));
        Assert.True(SecretScanner.ContainsSecret($"{{\"env\": {{\"ANTHROPIC_API_KEY\": \"{AnthropicKey}\"}}}}"));
        Assert.True(SecretScanner.ContainsSecret("-----BEGIN RSA " + "PRIVATE KEY-----"));
        Assert.True(SecretScanner.ContainsSecret("\"api_key\": \"Zx81kq0Pm2Rt7Vw4Yb6N\""));

        Assert.False(SecretScanner.ContainsSecret("\"token\": \"${GITHUB_TOKEN}\""));
        Assert.False(SecretScanner.ContainsSecret("Never write a password or a token in a file."));
        Assert.False(SecretScanner.ContainsSecret("{\"permissions\": {\"allow\": [\"Bash(git status)\"]}, \"model\": \"opus\"}"));
        var binary = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0 }.Concat(Encoding.UTF8.GetBytes(GitHubToken)).ToArray();
        Assert.False(SecretScanner.IsSecret("logo.png", binary));
    }

    [Fact]
    public void Planner_ThreeWay()
    {
        var none = new HashSet<string>();
        Dictionary<string, string> D(params (string K, string V)[] e) => e.ToDictionary(x => x.K, x => x.V);

        // Premier passage : le dépôt l'emporte, rien n'est supprimé.
        var first = SyncPlanner.Plan(D(("a", "1"), ("b", "1"), ("c", "1")), D(("b", "2"), ("c", "1"), ("d", "1")), null, none);
        Assert.Equal([new("a", SyncActionKind.Push), new("b", SyncActionKind.Pull), new SyncAction("d", SyncActionKind.Pull)], first);

        var baseline = D(("mod-l", "0"), ("mod-r", "0"), ("del-l", "0"), ("del-r", "0"), ("both", "0"), ("same", "0"), ("skip", "0"));
        var local = D(("mod-l", "1"), ("mod-r", "0"), ("del-r", "0"), ("both", "1"), ("same", "5"), ("skip", "1"), ("new-l", "1"));
        var remote = D(("mod-l", "0"), ("mod-r", "1"), ("del-l", "0"), ("both", "2"), ("same", "5"), ("skip", "0"), ("new-r", "1"));
        var plan = SyncPlanner.Plan(local, remote, baseline, new HashSet<string> { "skip" });

        Assert.Equal(
        [
            new("both", SyncActionKind.Conflict), new("del-l", SyncActionKind.DeleteRemote), new("del-r", SyncActionKind.DeleteLocal),
            new("mod-l", SyncActionKind.Push), new("mod-r", SyncActionKind.Pull), new("new-l", SyncActionKind.Push),
            new SyncAction("new-r", SyncActionKind.Pull),
        ], plan);
    }

    [Fact]
    public async Task Synchronizer_NewPc_RestoresWithBackup_ExcludesSecrets_AndImportsSettings()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "claude");
        var sync = Path.Combine(temp.Path, "sync");
        var repository = new FolderRepository(Path.Combine(sync, "repo"));
        Write(config, "CLAUDE.md", "local");
        Write(config, "commands/local.md", "mine");
        Write(config, "settings.json", $"{{\"env\": {{\"ANTHROPIC_API_KEY\": \"{AnthropicKey}\"}}}}");
        Write(config, ".credentials.json", "{}");
        Write(repository.Directory, "claude/CLAUDE.md", "remote");
        Write(repository.Directory, "claude/skills/s/SKILL.md", "skill");
        Write(repository.Directory, ConfigSelection.HaictorSettingsKey,
            Encoding.UTF8.GetString(SharedAppSettings.Export(new AppSettings { Theme = ThemeChoice.Dark })));
        var settings = new AppSettings();
        var synchronizer = new ConfigSynchronizer(repository, config, sync, () => SharedAppSettings.Export(settings),
            json => SharedAppSettings.Import(settings, json), () => new DateTime(2026, 11, 13, 9, 5, 0));
        var state = new SyncState { Repository = "owner/claude-config" };

        var report = await synchronizer.RunAsync(state);

        Assert.True(report.Succeeded);
        Assert.Equal("remote", Read(config, "CLAUDE.md"));
        Assert.Equal("skill", Read(config, "skills/s/SKILL.md"));
        Assert.Equal(ThemeChoice.Dark, settings.Theme);
        Assert.Equal(Path.Combine(sync, "backups", "20261113_0905"), report.BackupDirectory);
        Assert.Equal("local", Read(report.BackupDirectory!, "claude/CLAUDE.md"));
        Assert.Equal("mine", Read(repository.Directory, "claude/commands/local.md"));
        Assert.Equal(["claude/settings.json"], report.ExcludedSecrets);
        Assert.False(File.Exists(Path.Combine(repository.Directory, "claude", "settings.json")));
        Assert.False(File.Exists(Path.Combine(repository.Directory, "claude", ".credentials.json")));
        Assert.Equal(new DateTime(2026, 11, 13, 9, 5, 0), state.LastSync);
        Assert.False(synchronizer.HasLocalChanges(state));
        Write(config, "commands/local.md", "changed");
        Assert.True(synchronizer.HasLocalChanges(state));
    }

    [Fact]
    public async Task Synchronizer_PropagatesDeletions_ReportsConflicts_AndResolvesThem()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "claude");
        var sync = Path.Combine(temp.Path, "sync");
        var repository = new FolderRepository(Path.Combine(sync, "repo"));
        Write(config, "CLAUDE.md", "v1");
        Write(config, "agents/a.md", "a");
        Write(config, "commands/c.md", "c");
        var synchronizer = new ConfigSynchronizer(repository, config, sync);
        var state = new SyncState { Repository = "owner/claude-config" };
        await synchronizer.RunAsync(state);

        File.Delete(Path.Combine(config, "agents", "a.md"));
        File.Delete(Path.Combine(repository.Directory, "claude", "commands", "c.md"));
        Write(config, "CLAUDE.md", "local v2");
        Write(repository.Directory, "claude/CLAUDE.md", "remote v2");
        Write(repository.Directory, "claude/skills/leak/SKILL.md", $"token: {GitHubToken}");
        var report = await synchronizer.RunAsync(state);

        Assert.False(File.Exists(Path.Combine(repository.Directory, "claude", "agents", "a.md")));
        Assert.False(File.Exists(Path.Combine(config, "commands", "c.md")));
        Assert.Equal("c", Read(report.BackupDirectory!, "claude/commands/c.md"));
        Assert.False(File.Exists(Path.Combine(repository.Directory, "claude", "skills", "leak", "SKILL.md")));
        Assert.False(File.Exists(Path.Combine(config, "skills", "leak", "SKILL.md")));
        Assert.Equal(["claude/skills/leak/SKILL.md"], report.ExcludedSecrets);
        Assert.Equal(["claude/CLAUDE.md"], report.Conflicts);
        Assert.Equal("local v2", Read(config, "CLAUDE.md"));
        Assert.Equal("remote v2", Read(repository.Directory, "claude/CLAUDE.md"));

        synchronizer.ResolveConflicts(state, keepLocal: true);
        report = await synchronizer.RunAsync(state);

        Assert.Empty(report.Conflicts);
        Assert.Equal("local v2", Read(repository.Directory, "claude/CLAUDE.md"));
    }

    [Fact]
    public async Task Synchronizer_MovesLegacyHaicDocuments_ToHaictorFolder()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "claude");
        var sync = Path.Combine(temp.Path, "sync");
        var repository = new FolderRepository(Path.Combine(sync, "repo"));
        Write(repository.Directory, "haic/settings.json",
            Encoding.UTF8.GetString(SharedAppSettings.Export(new AppSettings { Theme = ThemeChoice.Dark })));
        var settings = new AppSettings();
        var synchronizer = new ConfigSynchronizer(repository, config, sync, () => SharedAppSettings.Export(settings),
            json => SharedAppSettings.Import(settings, json));
        var state = new SyncState { Repository = "owner/claude-config" };
        // Réglages locaux inchangés depuis la dernière synchronisation, faite sous l'ancienne clé.
        state.Base["haic/settings.json"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(SharedAppSettings.Export(settings)));

        var report = await synchronizer.RunAsync(state);

        Assert.True(report.Succeeded);
        Assert.Equal(ThemeChoice.Dark, settings.Theme);
        Assert.False(Directory.Exists(Path.Combine(repository.Directory, "haic")));
        Assert.True(File.Exists(Path.Combine(repository.Directory, "haictor", "settings.json")));
        Assert.DoesNotContain("haic/settings.json", state.Base.Keys);
        Assert.Contains(ConfigSelection.HaictorSettingsKey, state.Base.Keys);
    }

    [Fact]
    public void SharedSettings_LeaveMachineSettingsAlone()
    {
        var source = new AppSettings { Theme = ThemeChoice.Light, SidebarWidth = 420, LastFolder = @"C:\A", NotifyWhenSessionWaits = false };
        var json = Encoding.UTF8.GetString(SharedAppSettings.Export(source));
        Assert.Contains("\"theme\"", json);
        Assert.DoesNotContain("sidebar_width", json);
        Assert.DoesNotContain("last_folder", json);
        Assert.DoesNotContain("\r", json);

        var target = new AppSettings { SidebarWidth = 250, LastFolder = @"D:\B" };
        Assert.True(SharedAppSettings.Import(target, Encoding.UTF8.GetBytes(json)));
        Assert.Equal(ThemeChoice.Light, target.Theme);
        Assert.False(target.NotifyWhenSessionWaits);
        Assert.Equal(250, target.SidebarWidth);
        Assert.Equal(@"D:\B", target.LastFolder);
        Assert.False(SharedAppSettings.Import(target, "{ broken"u8.ToArray()));
    }

    [Fact]
    public void CommandLine_QuotesLikeWindows()
    {
        Assert.Equal("""a "b c" "" "x\"y" C:\dir\ "C:\P F\\" "!'C:/P F/gh.exe' auth" """.TrimEnd(),
            CommandLine.Join(["a", "b c", "", "x\"y", @"C:\dir\", @"C:\P F\", "!'C:/P F/gh.exe' auth"]));
    }

    [Fact]
    public async Task GitHubCli_ParsesStatusCodeRepositories_AndCreation()
    {
        var runner = new FakeProcessRunner(request => request.Arguments switch
        {
            var a when a.StartsWith("auth status") => (0, "github.com\n  ✓ Logged in to github.com account octo-cat (keyring)\n"),
            var a when a.StartsWith("auth login") => (0, "! First copy your one-time code: AB12-CD34\nOpen this URL to continue\n"),
            var a when a.StartsWith("repo list") => (0, "octo-cat/zeta\nocto-cat/claude-config\n"),
            var a when a.StartsWith("repo create") => (0, "https://github.com/octo-cat/claude-config\n"),
            _ => (1, "unexpected"),
        });
        var cli = new GitHubCli(runner, @"C:\bin\gh.exe");
        string? code = null;

        Assert.Equal("octo-cat", await cli.AccountAsync());
        Assert.Equal("octo-cat", await cli.LoginAsync(c => code = c));
        Assert.Equal("AB12-CD34", code);
        Assert.Equal(["octo-cat/claude-config", "octo-cat/zeta"], await cli.PrivateRepositoriesAsync());
        Assert.Equal("octo-cat/claude-config", await cli.CreatePrivateRepositoryAsync("claude-config"));
        Assert.All(runner.Requests, r => Assert.Equal("1", r.Variables!["GH_PROMPT_DISABLED"]));
        await Assert.ThrowsAsync<GitHubCliException>(() => cli.LogoutAsync("octo-cat"));
        Assert.Null(await new GitHubCli(new FakeProcessRunner(_ => (1, "You are not logged in")), @"C:\bin\gh.exe").AccountAsync());
    }

    [Fact]
    public async Task GitRepository_TwoPcsThroughLocalBareRepository()
    {
        // git réel, sur un dépôt nu local et temporaire : aucun accès réseau, GitHub CLI non utilisé.
        if (ExecutableLocator.FromRegistry().Find("git") is not { } git)
            return;
        using var temp = new TempDirectory();
        var bare = Path.Combine(temp.Path, "remote.git");
        var runner = new ProcessRunner();
        var init = await runner.RunAsync(new ProcessRequest(git, CommandLine.Join(["init", "--quiet", "--bare", "--initial-branch=main", bare]), TimeSpan.FromSeconds(30)));
        Assert.True(init.Succeeded, init.Output);

        async Task<(ConfigSynchronizer Sync, string Config)> Pc(string name)
        {
            var root = Path.Combine(temp.Path, name);
            var repository = new GitSyncRepository(runner, Path.Combine(root, "sync", "repo"), git, null, () => "tester", remoteUrl: _ => bare);
            return (new ConfigSynchronizer(repository, Path.Combine(root, "claude"), Path.Combine(root, "sync")), Path.Combine(root, "claude"));
        }

        var (syncA, configA) = await Pc("A");
        var (syncB, configB) = await Pc("B");
        var stateA = new SyncState { Repository = "owner/claude-config" };
        var stateB = new SyncState { Repository = "owner/claude-config" };
        Write(configA, "CLAUDE.md", "from A\n");
        Write(configB, "CLAUDE.md", "old B\n");

        var first = await syncA.RunAsync(stateA);
        Assert.True(first.Succeeded, first.Error);
        var restore = await syncB.RunAsync(stateB);
        Assert.True(restore.Succeeded, restore.Error);
        Assert.Equal("from A\n", Read(configB, "CLAUDE.md"));
        Assert.Equal("old B\n", Read(restore.BackupDirectory!, "claude/CLAUDE.md"));

        Write(configB, "commands/b.md", "from B\n");
        Assert.True((await syncB.RunAsync(stateB)).Succeeded);
        var back = await syncA.RunAsync(stateA);
        Assert.True(back.Succeeded, back.Error);
        Assert.Equal("from B\n", Read(configA, "commands/b.md"));
    }
}
