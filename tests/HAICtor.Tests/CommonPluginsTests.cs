using System.Text.Json;
using System.Windows;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Memory;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Providers.Common;
using HAICtor.Core.Providers.Common.Plugins;
using HAICtor.Core.Settings;
using HAICtor.Core.Sync;
using HAICtor.Sync;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>
/// Plugins et mémoire de la source commune : reprise, liens, choix, publication, retour en arrière. git réel sur des
/// dépôts locaux et temporaires, profils temporaires : ni réseau, ni configuration du poste.
/// </summary>
public sealed class CommonPluginsTests : IDisposable
{
    private static readonly string? Git = ExecutableLocator.FromRegistry().Find("git");

    private readonly TempDirectory _temp = new();
    private readonly FakeGitHubCli _github = new() { Account = "octo", Pushable = { "octo/outils" } };

    public void Dispose()
    {
        foreach (var link in Directory.EnumerateDirectories(_temp.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, MaxRecursionDepth = 4 })
                     .Where(folder => FolderLink.TargetOf(folder) is not null).ToList())
            FolderLink.Remove(link);
        foreach (var file in new DirectoryInfo(_temp.Path).EnumerateFiles("*", SearchOption.AllDirectories))
            file.Attributes = FileAttributes.Normal;
        _temp.Dispose();
    }

    private sealed record Computer(string Profile, CommonSource Source, CommonPlugins Plugins)
    {
        public string PathOf(string relative) => Path.Combine(Profile, relative.Replace('/', '\\'));

        public string Read(string relative) => File.ReadAllText(PathOf(relative));

        public void Write(string relative, string text) => CommonPluginsTests.Write(PathOf(relative), text);

        public Dictionary<string, bool> Enabled(string relative = ".claude/settings.json")
        {
            using var document = JsonDocument.Parse(Read(relative));
            return document.RootElement.GetProperty("enabledPlugins").EnumerateObject().ToDictionary(e => e.Name, e => e.Value.GetBoolean());
        }
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private Computer CreateComputer(string name = "poste un")
    {
        var profile = Path.Combine(_temp.Path, name);
        foreach (var agent in new[] { ".claude", ".codex", ".vibe" })
            Directory.CreateDirectory(Path.Combine(profile, agent));
        var source = CommonSource.ForProfile(profile);
        AgentLink[] agents =
        [
            new ClaudeLink(source, Path.Combine(profile, ".claude")),
            new CodexLink(source, Path.Combine(profile, ".codex")),
            new VibeLink(source, Path.Combine(profile, ".vibe")),
        ];
        return new Computer(profile, source, new CommonPlugins(source, new PluginDistribution(source, agents, Path.Combine(profile, "etat", "plugins.json")),
            _github, new GitCommand(new ProcessRunner(), Git!, null, () => "octo"), Path.Combine(profile, ".claude"), Remote));
    }

    private string Remote(string repository) => Path.Combine(_temp.Path, "distant", repository.Replace('/', '-') + ".git");

    private async Task<string> GitAsync(string? directory, params string[] arguments)
    {
        var result = await new GitCommand(new ProcessRunner(), Git!, null, () => "autre").RunAsync(directory, arguments);
        Assert.True(result.Succeeded, result.FailureMessage("git"));
        return result.Output;
    }

    /// <summary>Dépôt de deux plugins : "alpha" (skill, commande, serveur MCP) et "beta" (skill).</summary>
    private async Task CreateRepositoryAsync(string repository, string alpha = "alpha", string beta = "beta")
    {
        var work = Path.Combine(_temp.Path, "travail", repository.Replace('/', '-'));
        Write(Path.Combine(work, ".claude-plugin", "marketplace.json"),
            $$"""{ "name": "outils", "plugins": [ { "name": "{{alpha}}", "source": "./{{alpha}}", "description": "A" }, { "name": "{{beta}}", "source": "./{{beta}}", "description": "B" } ] }""");
        foreach (var plugin in new[] { alpha, beta })
        {
            Write(Path.Combine(work, plugin, ".claude-plugin", "plugin.json"), $$"""{ "name": "{{plugin}}", "version": "1.0.0" }""");
            Write(Path.Combine(work, plugin, "skills", "essai", "SKILL.md"), $"---\nname: essai\ndescription: Skill de {plugin}\n---\n\nTexte.\n");
        }
        Write(Path.Combine(work, alpha, "commands", "lancer.md"), "---\ndescription: Lance\n---\n\nLance.\n");
        Write(Path.Combine(work, alpha, ".mcp.json"),
            """{ "mcpServers": { "local": { "command": "${CLAUDE_PLUGIN_ROOT}/serveur.exe", "args": ["--a"], "env": { "CLE": "${CLE}" } }, "web": { "url": "https://exemple.invalid/mcp" } } }""");
        await GitAsync(null, "init", "--quiet", "--bare", "--initial-branch=main", Remote(repository));
        await GitAsync(null, "init", "--quiet", "--initial-branch=main", work);
        await GitAsync(work, "add", "--all");
        await GitAsync(work, "commit", "--quiet", "--message", "début");
        await GitAsync(work, "push", "--quiet", Remote(repository), "HEAD:main");
    }

    /// <summary>Poste où Claude Code a installé les plugins du dépôt : alpha activé, beta désactivé.</summary>
    private static void InstallInClaude(Computer computer)
    {
        computer.Write(".claude/plugins/known_marketplaces.json", """{ "outils": { "source": { "source": "github", "repo": "octo/outils" } } }""");
        computer.Write(".claude/settings.json",
            """{ "model": "opus", "enabledPlugins": { "alpha@outils": true, "beta@outils": false, "gamma@ailleurs": true } }""");
    }

    [Fact]
    public async Task Plugins_of_claude_are_taken_over_linked_then_given_back()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var computer = CreateComputer();
        InstallInClaude(computer);
        computer.Write("ancien/alpha/repere.txt", "ancien");
        Directory.CreateDirectory(computer.PathOf(".vibe/plugins"));
        FolderLink.Create(computer.PathOf(".vibe/plugins/alpha"), computer.PathOf("ancien/alpha"));
        computer.Write(".codex/config.toml", "model = \"gpt\"\n\n[mcp_servers.web]\nurl = \"https://autre.invalid\"\n");
        var toml = computer.Read(".codex/config.toml");

        Assert.Empty(await computer.Plugins.EnableAsync());

        Assert.True(computer.Plugins.Choices.Sources.Single().All);
        Assert.Equal(new Dictionary<string, bool> { ["alpha@skills-dir"] = true, ["beta@skills-dir"] = false, ["gamma@ailleurs"] = true }, computer.Enabled());
        Assert.Contains("\"model\": \"opus\"", computer.Read(".claude/settings.json"));
        // Un seul exemplaire : ce que lit chaque agent est le fichier de la source.
        computer.Write(".haictor/plugins/outils/alpha/skills/essai/SKILL.md", "---\nname: essai\ndescription: Corrigé\n---\n");
        foreach (var folder in new[] { ".claude/skills", ".codex/skills", ".vibe/plugins" })
            Assert.Contains("Corrigé", computer.Read(folder + "/alpha/skills/essai/SKILL.md"));
        Assert.True(Directory.Exists(computer.PathOf(".claude/skills/beta")));
        Assert.False(Path.Exists(computer.PathOf(".vibe/plugins/beta")));
        Assert.Equal(["/alpha:essai", "/alpha:lancer"], SlashCommandCatalog.Read(computer.PathOf(".claude"), null).Select(item => item.Name).Order());
        // Serveurs MCP pour Codex, sans toucher à celui que l'utilisateur a déjà déclaré.
        Assert.StartsWith(toml, computer.Read(".codex/config.toml"));
        Assert.Contains("[mcp_servers.\"local\"]", computer.Read(".codex/config.toml"));
        Assert.Contains("env_vars = [\"CLE\"]", computer.Read(".codex/config.toml"));
        Assert.DoesNotContain("exemple.invalid", computer.Read(".codex/config.toml"));

        await computer.Plugins.DisableAsync();

        Assert.Equal(new Dictionary<string, bool> { ["alpha@outils"] = true, ["beta@outils"] = false, ["gamma@ailleurs"] = true }, computer.Enabled());
        Assert.Equal("ancien", computer.Read(".vibe/plugins/alpha/repere.txt"));
        Assert.False(Path.Exists(computer.PathOf(".claude/skills/alpha")));
        Assert.Equal(toml, computer.Read(".codex/config.toml"));
        Assert.True(File.Exists(computer.PathOf(".haictor/plugins/outils/alpha/skills/essai/SKILL.md")));
    }

    [Fact]
    public async Task Correction_made_by_an_agent_is_published_and_received_by_the_other_computer()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var first = CreateComputer();
        InstallInClaude(first);
        await first.Plugins.EnableAsync();
        var second = CreateComputer("poste deux");
        second.Write(".haictor/plugins.json", first.Read(".haictor/plugins.json"));
        await second.Plugins.EnableAsync();

        first.Write(".codex/skills/alpha/skills/essai/SKILL.md", "---\nname: essai\ndescription: Du premier\n---\n");
        // Le second a corrigé un autre fichier du même plugin entre-temps : les deux corrections se rejoignent.
        second.Write(".vibe/plugins/alpha/commands/lancer.md", "---\ndescription: Du second\n---\n");
        Assert.Empty(await first.Plugins.SyncAsync());
        Assert.Equal(["alpha"], first.Plugins.ReportOf(first.Plugins.Choices.Sources[0])!.Published);
        Assert.Empty(await second.Plugins.SyncAsync());
        Assert.Empty(await first.Plugins.SyncAsync());

        foreach (var computer in new[] { first, second })
        {
            Assert.Contains("Du premier", computer.Read(".claude/skills/alpha/skills/essai/SKILL.md"));
            Assert.Contains("Du second", computer.Read(".claude/skills/alpha/commands/lancer.md"));
            Assert.Contains("1.0.2", computer.Read(".claude/skills/alpha/.claude-plugin/plugin.json"));
            Assert.Contains("1.0.0", computer.Read(".claude/skills/beta/.claude-plugin/plugin.json"));
        }

        // Mêmes lignes modifiées des deux côtés : rien n'est perdu ni envoyé, le problème est signalé.
        first.Write(".haictor/plugins/outils/beta/skills/essai/SKILL.md", "Un\n");
        second.Write(".haictor/plugins/outils/beta/skills/essai/SKILL.md", "Deux\n");
        Assert.Empty(await first.Plugins.SyncAsync());
        Assert.Single(await second.Plugins.SyncAsync());
        Assert.Equal("Deux\n", second.Read(".claude/skills/beta/skills/essai/SKILL.md"));
        Assert.Single(await second.Plugins.SyncAsync());
        Assert.Equal("Deux\n", second.Read(".claude/skills/beta/skills/essai/SKILL.md"));
    }

    [Fact]
    public async Task Secret_or_missing_right_keeps_the_correction_on_the_computer()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var computer = CreateComputer();
        InstallInClaude(computer);
        await computer.Plugins.EnableAsync();
        const string file = ".haictor/plugins/outils/alpha/skills/essai/SKILL.md";

        computer.Write(file, "gh" + "p_" + new string('a', 18) + "1234567890abcdef1234\n");
        Assert.Contains("alpha/skills/essai/SKILL.md", Assert.Single(await computer.Plugins.SyncAsync()));
        Assert.DoesNotContain("gh" + "p_", await GitAsync(Remote("octo/outils"), "show", "main:alpha/skills/essai/SKILL.md"));

        _github.Pushable.Clear();
        computer.Write(file, "Correction locale\n");
        Assert.Single(await computer.Plugins.SyncAsync());
        Assert.Equal("Correction locale\n", computer.Read(file));
        Assert.DoesNotContain("Correction", await GitAsync(Remote("octo/outils"), "show", "main:alpha/skills/essai/SKILL.md"));
    }

    [Fact]
    public async Task Project_choice_reaches_every_agent_and_goes_back_to_the_default_list()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var computer = CreateComputer();
        InstallInClaude(computer);
        computer.Write("projet/.claude/settings.local.json", """{ "permissions": {} }""");
        await computer.Plugins.EnableAsync();

        await computer.Plugins.SetActiveAsync("beta", "~/projet", true);
        await computer.Plugins.SetActiveAsync("alpha", "~/projet", false);

        Assert.Equal(["beta"], computer.Plugins.Choices.Projects["~/projet"]);
        Assert.Equal(new Dictionary<string, bool> { ["alpha@skills-dir"] = false, ["beta@skills-dir"] = true }, computer.Enabled("projet/.claude/settings.local.json"));
        Assert.Equal(["/beta:essai"], SlashCommandCatalog.Read(computer.PathOf(".claude"), computer.PathOf("projet")).Select(item => item.Name));
        foreach (var agent in new[] { "codex", "vibe" })
        {
            var inside = await ContextAsync(computer, agent, "projet");
            Assert.Contains("do not use their skills: alpha", inside);
            Assert.Contains("beta:essai", inside);
            var outside = await ContextAsync(computer, agent, "");
            Assert.DoesNotContain("beta:essai", outside);
            Assert.Equal(agent == "codex", outside.Contains("/alpha:lancer"));
        }

        await computer.Plugins.ChangeAsync(choices => choices.Projects.Remove("~/projet"));
        Assert.DoesNotContain("enabledPlugins", computer.Read("projet/.claude/settings.local.json"));
        Assert.DoesNotContain("beta:essai", await ContextAsync(computer, "codex", "projet"));
    }

    private static async Task<string> ContextAsync(Computer computer, string agent, string folder)
    {
        computer.Write(".haictor/HAICtor.md", "Consigne.\n");
        computer.Source.WriteScript();
        var result = await new ProcessRunner().RunAsync(new ProcessRequest("powershell",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{computer.Source.ScriptFile}\" {agent}", TimeSpan.FromSeconds(60),
            WorkingDirectory: Path.TrimEndingDirectorySeparator(computer.PathOf(folder))));
        Assert.True(result.Succeeded, result.FailureMessage("powershell"));
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.EnumerateObject().First().Value.EnumerateObject().Last().Value.GetString()!;
    }

    [Fact]
    public async Task Third_party_repository_only_gives_the_plugins_that_are_installed()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("tiers/catalogue", "gamma", "delta");
        var computer = CreateComputer();
        await computer.Plugins.EnableAsync();

        Assert.Empty(await computer.Plugins.AddSourceAsync("tiers/catalogue"));
        Assert.Empty(computer.Plugins.Installed());
        Assert.Equal(["gamma", "delta"], computer.Plugins.Available().Select(item => item.Plugin.Name));

        Assert.Empty(await computer.Plugins.InstallAsync("tiers-catalogue", "gamma", true));
        Assert.True(Directory.Exists(computer.PathOf(".codex/skills/gamma")));
        Assert.False(Path.Exists(computer.PathOf(".codex/skills/delta")));

        await computer.Plugins.InstallAsync("tiers-catalogue", "gamma", false);
        Assert.False(Path.Exists(computer.PathOf(".codex/skills/gamma")));
        Assert.True(File.Exists(computer.PathOf(".haictor/plugins/tiers-catalogue/gamma/.claude-plugin/plugin.json")));
    }

    [Fact]
    public async Task Real_folder_of_the_user_is_never_replaced()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var computer = CreateComputer();
        InstallInClaude(computer);
        computer.Write(".codex/skills/alpha/SKILL.md", "Le mien");

        Assert.Single(await computer.Plugins.EnableAsync());
        await computer.Plugins.DisableAsync();

        Assert.Equal("Le mien", computer.Read(".codex/skills/alpha/SKILL.md"));
    }

    [Fact]
    public void External_plugins_only_come_from_safe_addresses()
    {
        var folder = Path.Combine(_temp.Path, "catalogue");
        Write(Path.Combine(folder, ".claude-plugin", "marketplace.json"), """
            { "plugins": [
              { "name": "bon", "source": { "source": "git-subdir", "url": "https://exemple.invalid/a.git", "path": "p", "sha": "abc" } },
              { "name": "local", "source": { "source": "url", "url": "ext::commande" } },
              { "name": "option", "source": { "source": "url", "url": "https://exemple.invalid/a.git", "ref": "--upload-pack=x" } },
              { "name": "../sortie", "source": "./x" },
              { "name": "dehors", "source": "../.." } ] }
            """);
        var plugins = new PluginMarketplace(folder).Plugins();
        Assert.Equal(["bon", "local", "option", "dehors"], plugins.Select(plugin => plugin.Name));
        Assert.Equal(["bon"], plugins.Where(plugin => plugin.External is not null || plugin.Folder is not null).Select(plugin => plugin.Name));
    }

    [Fact]
    public async Task Command_of_a_shared_plugin_is_written_in_place_and_published()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var computer = CreateComputer();
        InstallInClaude(computer);
        await computer.Plugins.EnableAsync();
        var config = computer.PathOf(".claude");
        var repository = new PluginRepository(_github, (_, _) => throw new InvalidOperationException(), new FakeClaudeExtensions("", "")) { Shared = computer.Plugins };
        var manager = new CustomCommandManager(config, null, repository, File.Delete);
        await manager.LoadTargetsAsync();
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, null)!, "publier", "Publie", "Publie.", null, null);

        var personal = manager.Read().Single(command => command.Name == "publier");
        var moved = await manager.MoveAsync(personal, Assert.Single(manager.Locations, location => location.Plugin is not null));

        Assert.True(moved.Succeeded, moved.Message);
        Assert.Contains("Publie.", await GitAsync(Remote("octo/outils"), "show", "main:alpha/commands/publier.md"));
        Assert.Contains("1.0.1", await GitAsync(Remote("octo/outils"), "show", "main:alpha/.claude-plugin/plugin.json"));
    }

    [Fact]
    public async Task Memory_of_claude_is_copied_and_shared_then_given_back()
    {
        var computer = CreateComputer();
        computer.Write(".claude/settings.json", """{ "autoMemoryDirectory": "D:/ailleurs" }""");
        computer.Write(".claude/projects/C--a-Projet/s.jsonl", "{\"type\":\"x\"}\n{\"cwd\":\"C:\\\\a\\\\Projet\"}\n");
        computer.Write(".claude/projects/C--a-Projet/memory/MEMORY.md", "# Index\n\n- [Fait](fait.md) : détail, [site](https://exemple.invalid)\n");
        computer.Write(".claude/projects/C--a-Projet/memory/fait.md", "Le fait.\n");
        computer.Write(".claude/projects/C--vide/s.jsonl", "");
        var memory = new CommonMemory(computer.Source, computer.PathOf(".claude/projects"));

        var project = Assert.Single(memory.Existing());
        Assert.Equal(("Projet", 2), (project.Name, project.Files));
        memory.Import([project]);
        memory.Import([project]);
        await computer.Plugins.SetMemoryAsync(true);

        var index = computer.Read(".haictor/memory/MEMORY.md");
        Assert.Contains("## Projet\n\n### Index\n\n- [Fait](C--a-Projet/fait.md) : détail, [site](https://exemple.invalid)\n", index);
        Assert.Equal(index.IndexOf("## Projet"), index.LastIndexOf("## Projet"));
        Assert.Equal("Le fait.\n", computer.Read(".haictor/memory/C--a-Projet/fait.md"));
        Assert.Contains("\"~/.haictor/memory\"", computer.Read(".claude/settings.json"));
        Assert.Contains("C--a-Projet/fait.md", await ContextAsync(computer, "vibe", ""));
        Assert.Contains(MemoryScope.ForUser(computer.PathOf(".claude"), computer.Source).ListFiles(), file => file.Label == @"C--a-Projet\fait.md");
        Assert.NotNull(ConfigSelection.SourceKeyOf(computer.Source.Directory, computer.PathOf(".haictor/memory/C--a-Projet/fait.md")));
        Assert.Null(ConfigSelection.SourceKeyOf(computer.Source.Directory, computer.PathOf(".haictor/plugins/outils/x.md")));

        await computer.Plugins.SetMemoryAsync(false);
        Assert.Contains("D:/ailleurs", computer.Read(".claude/settings.json"));
        Assert.DoesNotContain("fait.md", await ContextAsync(computer, "vibe", ""));
    }

    [Fact]
    public Task Settings_share_the_plugins_choose_them_by_project_and_give_them_back() => UiThread.Run(ShareFromSettingsAsync);

    /// <summary>Exécuté sur le fil de l'interface : la vue suit les listes du modèle.</summary>
    private async Task ShareFromSettingsAsync()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        await CreateRepositoryAsync("tiers/catalogue", "gamma", "delta");
        var computer = CreateComputer();
        InstallInClaude(computer);
        Directory.CreateDirectory(computer.PathOf("projet"));
        computer.Write(".claude/projects/C--a-Projet/s.jsonl", "{\"cwd\":\"C:\\\\a\\\\Projet\"}\n");
        computer.Write(".claude/projects/C--a-Projet/memory/MEMORY.md", "- Fait\n");
        var dialogs = new ScriptedDialogs();
        foreach (var answer in new object?[] { true, "https://github.com/tiers/catalogue.git", true })
            dialogs.Answers.Enqueue(answer);
        var changes = 0;
        using var model = new CommonPluginsViewModel(computer.Plugins, new CommonMemory(computer.Source, computer.PathOf(".claude/projects")),
            computer.Source, dialogs, () => [("Projet", computer.PathOf("projet")), ("Sans dossier", "")], () => changes++);
        Show("1_inactifs", view =>
        {
            Assert.Equal(Visibility.Visible, view.ShareButton.Visibility);
            Assert.Equal(Visibility.Collapsed, view.SharedPanel.Visibility);
        });

        await model.EnableAsync();
        await model.AddSourceAsync();
        Assert.Equal(["delta", "gamma"], model.Available.Select(plugin => plugin.Name));
        model.SelectedAvailable = model.Available[1];
        await model.InstallAsync();
        Assert.Equal([("alpha", true, false), ("beta", false, false), ("gamma", true, true)],
            model.Rows.Select(row => (row.Name, row.IsActive, row.CanRemove)));

        Assert.Equal(["Default list", "Projet"], model.Scopes.Select(scope => scope.Name));
        model.Scope = model.Scopes[1];
        Assert.False(model.HasOwnList);
        model.Rows[1].IsActive = true;
        // HasOwnList est vrai dès le choix en mémoire, avant que l'opération n'écrive les réglages du projet : attendre sa fin.
        await WaitAsync(() => model.HasOwnList && !model.IsBusy);
        Assert.True(computer.Enabled("projet/.claude/settings.local.json")["beta@skills-dir"]);
        Show("2_projet", view => Assert.Equal(Visibility.Visible, view.SharedPanel.Visibility));
        await model.UseDefaultListAsync();
        Assert.False(model.HasOwnList);

        await model.ShareMemoryAsync();
        Assert.Contains("Projet (1)", dialogs.Questions[^1]);
        Assert.True(model.HasMemory);
        Show("3_memoire", view => Assert.Equal(Visibility.Visible, view.UnshareMemoryButton.Visibility));

        Assert.True(await model.WithdrawAsync());
        Assert.False(model.IsEnabled);
        Assert.False(model.HasMemory);
        Assert.False(Path.Exists(computer.PathOf(".codex/skills/alpha")));
        Assert.True(computer.Enabled()["alpha@outils"]);
        Assert.True(changes >= 6);

        void Show(string name, Action<CommonPluginsView> check) => UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var view = new CommonPluginsView(model);
                var host = new System.Windows.Controls.Border { Child = view };
                host.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ApplicationBackgroundBrush");
                host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                UiThread.Render(host, 520, 560, Path.Combine(Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? _temp.Path, $"plugins_communs_{name}.png"));
                check(view);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
                model.Reload();
            }
        });
    }

    [Fact]
    public async Task Extensions_leave_the_shared_plugins_to_the_common_source()
    {
        var computer = CreateComputer();
        computer.Write("source/alpha/a.txt", "");
        computer.Write(".claude/skills/perso/a.txt", "");
        FolderLink.Create(computer.PathOf(".claude/skills/alpha"), computer.PathOf("source/alpha"));
        var claude = new FakeClaudeExtensions("""
            {"installed":[{"id":"alpha@skills-dir","enabled":true,"installPath":"x"},{"id":"perso@skills-dir","enabled":true,"installPath":"y"},
              {"id":"outils@jbr","enabled":true,"installPath":"z"}],"available":[]}
            """, "");
        var model = new ExtensionsViewModel(claude, new ScriptedDialogs(), () => null, _ => { }, computer.PathOf(".claude"));
        await model.LoadAsync();
        Assert.Equal(["outils", "perso"], model.Plugins.Select(row => row.Name));
    }

    [Fact]
    public async Task Choices_received_from_another_computer_are_seen_once()
    {
        if (Git is null)
            return;
        await CreateRepositoryAsync("octo/outils");
        var computer = CreateComputer();
        InstallInClaude(computer);
        await computer.Plugins.EnableAsync();
        Assert.False(computer.Plugins.HasReceivedChoices());

        computer.Write(".haictor/plugins.json", computer.Read(".haictor/plugins.json").Replace("beta", "alpha"));
        Assert.True(computer.Plugins.HasReceivedChoices());
        Assert.Empty(await computer.Plugins.SyncAsync());

        Assert.False(computer.Plugins.HasReceivedChoices());
        Assert.Equal((false, true), (computer.Enabled()["alpha@skills-dir"], computer.Enabled()["beta@skills-dir"]));
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(50);
        Assert.True(condition());
    }
}
