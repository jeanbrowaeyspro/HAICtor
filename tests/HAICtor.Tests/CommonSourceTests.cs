using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;
using HAICtor.Core.Localization;
using HAICtor.Core.Memory;
using HAICtor.Core.Providers.Common;
using HAICtor.Core.Settings;
using HAICtor.Core.Sync;
using HAICtor.Sync;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>
/// Source commune des consignes des agents : découpage, renvois, retour en arrière, synchronisation. Tout se passe dans
/// un profil temporaire, jamais dans la configuration du poste.
/// </summary>
public sealed class CommonSourceTests : IDisposable
{
    private const string General = "- Réponds en français, une étape à la fois, sans détour.";
    private const string ClaudeOnly = "- Utilise l'outil AskUserQuestion pour les questions fermées.";
    private const string Domain = "- Une règle du code automate, assez longue pour compter.";
    private const string RuleText = "---\npaths:\n  - \"**/*.st\"\n---\n\n" + Domain + "\n";
    private const string OldHooks = "[[hooks]]\nname = \"ancien\"\ntype = \"session_start\"\ncommand = \"python ancien.py\"\n";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private sealed record Computer(string Profile, CommonSourceManager Manager)
    {
        public string PathOf(string relative) => Path.Combine(Profile, relative.Replace('/', '\\'));

        public string Read(string relative) => File.ReadAllText(PathOf(relative));

        public bool Has(string relative) => File.Exists(PathOf(relative));

        public void Write(string relative, string text, bool mark = false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(relative))!);
            File.WriteAllText(PathOf(relative), text, new UTF8Encoding(mark));
        }

        /// <summary>Contenu de tous les fichiers des dossiers des trois agents.</summary>
        public Dictionary<string, string> Agents() => new[] { ".claude", ".codex", ".vibe" }.Select(PathOf).Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .ToDictionary(path => Path.GetRelativePath(Profile, path), path => Convert.ToHexString(File.ReadAllBytes(path)));

        public LinkState State(string id) => Manager.Agents.Single(agent => agent.Id == id).Check();
    }

    private Computer CreateComputer(string name, params string[] agents)
    {
        var profile = Path.Combine(_temp.Path, name);
        foreach (var agent in agents)
            Directory.CreateDirectory(Path.Combine(profile, agent));
        var source = CommonSource.ForProfile(profile);
        return new Computer(profile, new CommonSourceManager(source,
        [
            new ClaudeLink(source, Path.Combine(profile, ".claude")),
            new CodexLink(source, Path.Combine(profile, ".codex")),
            new VibeLink(source, Path.Combine(profile, ".vibe")),
        ], Path.Combine(profile, "etat")));
    }

    /// <summary>Poste avec des consignes à découper : fins de ligne et marque d'ordre des octets variées.</summary>
    private Computer CreateExisting(string name = "poste un")
    {
        var computer = CreateComputer(name, ".claude", ".codex", ".vibe");
        computer.Write(".claude/CLAUDE.md", $"# Consignes\r\n\r\n{General}\r\n{ClaudeOnly}\r\n", mark: true);
        computer.Write(".claude/rules/automate.md", RuleText);
        computer.Write(".claude/settings.json", "{}");
        computer.Write(".codex/AGENTS.md", "Lis les consignes de l'autre agent.\n");
        computer.Write(".codex/hooks.json", """{ "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "fin.cmd" } ] } ] } }""");
        computer.Write(".vibe/hooks.toml", OldHooks);
        return computer;
    }

    /// <summary>Ce que rendrait l'agent chargé du découpage.</summary>
    private static SplitProposal Propose(Computer computer, string general = General)
    {
        var proposal = computer.Manager.PrepareProposal();
        void Write(string relative, string text)
        {
            var path = Path.Combine(proposal.ProposedFolder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        Write("haictor/HAICtor.md", $"# Consignes\n\n{general}\n");
        Write("haictor/rules/automate.md", RuleText);
        Write("claude/CLAUDE.md", ClaudeOnly + "\n");
        Write("vibe/hooks.toml", "");
        return proposal;
    }

    [Fact]
    public void Enable_moves_the_instructions_to_the_source_and_links_every_agent()
    {
        var computer = CreateExisting();
        var proposal = Propose(computer);
        var before = computer.Agents();

        var check = computer.Manager.Check(proposal);
        Assert.Empty(check.Problems);
        Assert.Empty(check.DuplicatedLines);
        Assert.Equal(["Lis les consignes de l'autre agent."], check.MissingLines);
        Assert.Equal(before, computer.Agents());

        computer.Manager.Enable(proposal);

        Assert.True(computer.Manager.IsEnabled);
        Assert.Equal($"@~/.haictor/HAICtor.md\n\n{ClaudeOnly}\n", computer.Read(".claude/CLAUDE.md"));
        Assert.EndsWith("\n@~/.haictor/rules/automate.md\n", computer.Read(".claude/rules/haictor.md"));
        Assert.False(computer.Has(".claude/rules/automate.md"));
        Assert.Equal(RuleText, computer.Read(".haictor/rules/automate.md"));
        Assert.Contains("~/.haictor/HAICtor.md", computer.Read(".codex/AGENTS.md"));
        using var hooks = JsonDocument.Parse(computer.Read(".codex/hooks.json"));
        Assert.Equal("fin.cmd", hooks.RootElement.GetProperty("hooks").GetProperty("Stop")[0].GetProperty("hooks")[0].GetProperty("command").GetString());
        Assert.EndsWith("context.ps1\" codex", hooks.RootElement.GetProperty("hooks").GetProperty("SessionStart")[0].GetProperty("hooks")[0].GetProperty("command").GetString());
        Assert.DoesNotContain("ancien", computer.Read(".vibe/hooks.toml"));
        Assert.All(new[] { "claude", "codex", "vibe" }, id => Assert.Equal(LinkState.InPlace, computer.State(id)));
        // Une consigne commune n'est plus écrite que dans la source.
        Assert.All(computer.Agents().Keys, file => Assert.DoesNotContain(General, computer.Read(file)));
    }

    [Fact]
    public void Disable_restores_the_original_files_byte_for_byte()
    {
        var computer = CreateExisting();
        var before = computer.Agents();
        computer.Manager.Enable(Propose(computer));

        Assert.Null(computer.Manager.Disable());

        Assert.Equal(before, computer.Agents());
        Assert.False(computer.Manager.IsEnabled);
        Assert.True(computer.Has(".haictor/HAICtor.md"));
        // Les fichiers d'origine répètent la source : une nouvelle activation repasse par une proposition.
        Assert.False(computer.Manager.CanEnableWithoutProposal);
        Assert.Throws<CommonSourceException>(() => computer.Manager.Enable(null));
        Assert.Equal(before, computer.Agents());
    }

    [Fact]
    public void Disable_after_a_restart_keeps_a_copy_of_the_files_modified_by_hand()
    {
        var computer = CreateExisting();
        var before = computer.Agents();
        computer.Manager.Enable(Propose(computer));
        computer.Write(".claude/CLAUDE.md", computer.Read(".claude/CLAUDE.md") + "- Ajout à la main.\n");

        var restarted = CreateComputer("poste un");
        Assert.True(restarted.Manager.IsEnabled);
        var backup = restarted.Manager.Disable();

        Assert.Contains("Ajout à la main", File.ReadAllText(Path.Combine(backup!, "claude", "CLAUDE.md")));
        Assert.Equal(before, computer.Agents());
    }

    [Fact]
    public void Link_changed_by_hand_is_reported_and_put_back_with_a_copy()
    {
        var computer = CreateExisting();
        computer.Manager.Enable(Propose(computer));
        computer.Write(".claude/CLAUDE.md", "- Sans renvoi.\n");
        computer.Write(".codex/hooks.json", computer.Read(".codex/hooks.json").Replace("\"timeout\": 30", "\"timeout\": 1"));
        computer.Write(".vibe/hooks.toml", "");

        Assert.Equal(LinkState.Modified, computer.State("claude"));
        Assert.Equal(LinkState.Modified, computer.State("codex"));
        Assert.Equal(LinkState.Absent, computer.State("vibe"));
        computer.Manager.Refresh();
        Assert.Equal("- Sans renvoi.\n", computer.Read(".claude/CLAUDE.md"));

        foreach (var agent in computer.Manager.Agents)
        {
            var backup = computer.Manager.Repair(agent);
            Assert.NotNull(backup);
            Assert.Equal(LinkState.InPlace, agent.Check());
        }
        Assert.Contains("- Sans renvoi.", computer.Read(".claude/CLAUDE.md"));
        Assert.Single(computer.Read(".codex/hooks.json").Split("context.ps1").Skip(1));
    }

    [Fact]
    public void Refresh_follows_the_rules_and_leaves_an_index_modified_by_hand()
    {
        var computer = CreateExisting();
        computer.Manager.Enable(Propose(computer));
        computer.Write(".haictor/rules/ihm/écran tactile.md", "Règle.\n");
        Assert.Equal(LinkState.Modified, computer.State("claude"));

        computer.Manager.Refresh();
        Assert.Contains("@~/.haictor/rules/ihm/écran\\ tactile.md\n", computer.Read(".claude/rules/haictor.md"));
        Assert.Equal(LinkState.InPlace, computer.State("claude"));

        computer.Write(".claude/rules/haictor.md", "Texte à moi\n");
        computer.Write(".haictor/rules/autre.md", "Autre.\n");
        computer.Manager.Refresh();
        Assert.Equal("Texte à moi\n", computer.Read(".claude/rules/haictor.md"));

        var before = computer.Agents().Count;
        File.Delete(computer.PathOf(".claude/rules/haictor.md"));
        computer.Manager.Refresh();
        Assert.Equal(before - 1, computer.Agents().Count);
    }

    [Fact]
    public void Failed_activation_changes_nothing()
    {
        var computer = CreateExisting();
        computer.Write(".vibe/hooks.toml", "hooks = []\n");
        var proposal = Propose(computer);
        File.WriteAllText(Path.Combine(proposal.ProposedFolder, "vibe", "hooks.toml"), "hooks = []\n");
        var before = computer.Agents();

        Assert.Throws<CommonSourceException>(() => computer.Manager.Enable(proposal));

        Assert.Equal(before, computer.Agents());
        Assert.False(computer.Has(".haictor/HAICtor.md"));
        Assert.False(computer.Manager.IsEnabled);
        Assert.NotNull(computer.Manager.Proposal);
    }

    [Fact]
    public void Check_reports_losses_repetitions_and_files_changed_meanwhile()
    {
        var computer = CreateExisting();
        var proposal = Propose(computer, general: ClaudeOnly);
        File.WriteAllText(Path.Combine(proposal.ProposedFolder, "claude", "settings.json"), "{}");
        computer.Write(".codex/AGENTS.md", "Changé.\n");

        var check = computer.Manager.Check(proposal);

        Assert.Contains(General, check.MissingLines);
        Assert.Equal([ClaudeOnly], check.DuplicatedLines);
        Assert.Contains(check.Problems, problem => problem.EndsWith("claude/settings.json"));
        Assert.Contains(check.Problems, problem => problem.EndsWith("codex/AGENTS.md"));
        Assert.Throws<CommonSourceException>(() => computer.Manager.Enable(proposal));
    }

    [Fact]
    public void Absent_agent_is_ignored()
    {
        var computer = CreateComputer("sans codex", ".claude");
        computer.Write(".claude/CLAUDE.md", General + "\n");
        var proposal = computer.Manager.PrepareProposal();
        Directory.CreateDirectory(Path.Combine(proposal.ProposedFolder, "haictor"));
        File.WriteAllText(Path.Combine(proposal.ProposedFolder, "haictor", "HAICtor.md"), General + "\n");

        computer.Manager.Enable(proposal);

        Assert.Equal("@~/.haictor/HAICtor.md\n", computer.Read(".claude/CLAUDE.md"));
        Assert.False(Directory.Exists(computer.PathOf(".codex")));
        Assert.False(Directory.Exists(computer.PathOf(".vibe")));
    }

    [Fact]
    public async Task Second_computer_receives_the_source_then_only_adds_the_links()
    {
        var first = CreateExisting();
        first.Manager.Enable(Propose(first));
        first.Write(".haictor/rules/secret.md", "gh" + "p_" + new string('a', 18) + "1234567890abcdef1234\n");
        var remote = new FolderRepository(Path.Combine(_temp.Path, "depot"));
        var firstState = new SyncState { Repository = "moi/config" };
        var report = await Synchronizer(first, remote).RunAsync(firstState);

        Assert.True(report.Succeeded);
        Assert.Contains("haictor/rules/secret.md", report.ExcludedSecrets);
        Assert.True(File.Exists(Path.Combine(remote.Directory, "haictor", "HAICtor.md")));
        Assert.True(File.Exists(Path.Combine(remote.Directory, "haictor", "rules", "automate.md")));
        Assert.False(Directory.Exists(Path.Combine(remote.Directory, "haictor", "hooks")));

        var second = CreateComputer("poste deux", ".claude", ".codex", ".vibe");
        Assert.False(second.Manager.CanEnableWithoutProposal);
        var secondState = new SyncState { Repository = "moi/config" };
        await Synchronizer(second, remote).RunAsync(secondState);
        Assert.Equal(first.Read(".haictor/HAICtor.md"), second.Read(".haictor/HAICtor.md"));
        Assert.True(second.Manager.CanEnableWithoutProposal);

        second.Manager.Enable(null);
        Assert.All(second.Manager.Agents, agent => Assert.Equal(LinkState.InPlace, agent.Check()));

        // Règle changée sur le premier poste : reçue par le second, sans conflit.
        first.Write(".haictor/rules/automate.md", RuleText + "- Ajout.\n");
        Assert.True(Synchronizer(first, remote).HasLocalChanges(firstState));
        await Synchronizer(first, remote).RunAsync(firstState);
        report = await Synchronizer(second, remote).RunAsync(secondState);
        Assert.Empty(report.Conflicts);
        Assert.Contains("- Ajout.", second.Read(".haictor/rules/automate.md"));
    }

    private static ConfigSynchronizer Synchronizer(Computer computer, ISyncRepository remote) =>
        new(remote, computer.PathOf(".claude"), computer.PathOf("sync"), sourceDirectory: computer.PathOf(".haictor"));

    [Fact]
    public async Task Repository_source_is_left_alone_without_a_source_directory()
    {
        var computer = CreateExisting();
        var remote = new FolderRepository(Path.Combine(_temp.Path, "depot"));
        Directory.CreateDirectory(Path.Combine(remote.Directory, "haictor"));
        File.WriteAllText(Path.Combine(remote.Directory, "haictor", "HAICtor.md"), General);
        var state = new SyncState { Repository = "moi/config" };
        var synchronizer = new ConfigSynchronizer(remote, computer.PathOf(".claude"), computer.PathOf("sync"));

        Assert.True((await synchronizer.RunAsync(state)).Succeeded);

        Assert.True(File.Exists(Path.Combine(remote.Directory, "haictor", "HAICtor.md")));
        Assert.False(synchronizer.HasLocalChanges(state));
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("vibe")]
    public void Hook_script_gives_the_source_and_only_lists_the_filtered_rules(string agent)
    {
        var computer = CreateExisting("profil à espaces");
        computer.Manager.Enable(Propose(computer));
        computer.Write(".haictor/rules/generale.md", "- Règle générale, coût en €.\n");
        computer.Write(".haictor/rules/ligne.md", "---\npaths: \"**/*.yaml\"\n---\nTexte filtré.\n");
        var command = ((HookedAgentLink)computer.Manager.Agents.Single(a => a.Id == agent)).Command;

        // cmd /c retire la première et la dernière paire de guillemets.
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
        Assert.All(output, character => Assert.True(character < 128));
        using var json = JsonDocument.Parse(output);
        var context = agent == "codex"
            ? json.RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()!
            : json.RootElement.GetProperty("hook_specific_output").GetProperty("additional_context").GetString()!;
        Assert.Contains(General, context);
        Assert.Contains("- Règle générale, coût en €.", context);
        Assert.DoesNotContain(Domain, context);
        Assert.DoesNotContain("Texte filtré", context);
        Assert.Contains("automate.md: **/*.st", context);
        Assert.Contains("ligne.md: **/*.yaml", context);
    }

    [Fact]
    public void Global_memory_shows_the_source_before_the_agent_file()
    {
        var computer = CreateExisting();
        Assert.Equal(["CLAUDE.md"], Labels());
        computer.Manager.Enable(Propose(computer));
        Assert.Equal(["HAICtor.md", @"rules\automate.md", "CLAUDE.md"], Labels());

        IEnumerable<string> Labels() => MemoryScope.ForUser(computer.PathOf(".claude"), computer.Manager.Source).ListFiles().Select(f => f.Label);
    }

    [Fact]
    public void View_goes_from_the_proposal_to_the_activation_then_back()
    {
        var computer = CreateExisting();
        var before = computer.Agents();
        var opened = new List<(string Folder, string Prompt)>();
        var changes = 0;
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? _temp.Path;
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var dialogs = new ScriptedDialogs();
                foreach (var answer in new object?[] { true, true, true })
                    dialogs.Answers.Enqueue(answer);
                using var model = new CommonSourceViewModel(computer.Manager, dialogs,
                    (folder, prompt) => opened.Add((folder, prompt)), () => changes++);
                var view = new CommonSourceView(model);
                var host = new System.Windows.Controls.Border { Child = view };
                host.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ApplicationBackgroundBrush");
                host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                Render("1_inactive");
                Assert.Equal(Visibility.Visible, view.EnableButton.Visibility);
                Assert.Equal(Visibility.Collapsed, view.EnabledPanel.Visibility);

                model.Enable();
                Assert.Contains("claude, codex, vibe", Assert.Single(opened).Prompt);
                Assert.StartsWith("Propose le découpage", opened[0].Prompt);
                Assert.Equal(before, computer.Agents());
                Assert.False(model.CanValidate);

                WriteProposal(opened[0].Folder);
                model.Reload();
                Assert.True(model.CanValidate);
                Render("2_proposition");
                Assert.True(view.RemarksList.ActualHeight > 50, "les lignes absentes doivent être affichées");
                Assert.Equal(Visibility.Visible, view.ProposalButtons.Visibility);

                model.Validate();
                Assert.True(model.IsEnabled);
                Assert.Equal(3, model.Agents.Count);
                Assert.Equal(1, changes);
                computer.Write(".vibe/hooks.toml", "");
                model.Reload();
                Assert.True(model.Agents.Single(row => row.Agent.Id == "vibe").CanRepair);
                Render("3_active");

                model.DisableAsync().GetAwaiter().GetResult();
                Assert.False(model.IsEnabled);
                Assert.Equal(before, computer.Agents());

                void Render(string name)
                {
                    UiThread.Render(host, 520, 420, Path.Combine(captures, $"source_commune_{name}.png"));
                }
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });

        static void WriteProposal(string folder)
        {
            var target = Path.Combine(folder, "proposed", "haictor", "HAICtor.md");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, General + "\n" + ClaudeOnly + "\n");
        }
    }

    [Fact]
    public async Task Sync_command_gives_the_result_or_the_reason_of_the_refusal()
    {
        var computer = CreateExisting();
        computer.Manager.Enable(Propose(computer));
        var remote = new FolderRepository(Path.Combine(_temp.Path, "depot"));
        var refreshes = 0;
        using var sync = new ConfigSyncViewModel(new FakeGitHubCli(), _ => remote, computer.PathOf(".claude"), computer.PathOf("sync"),
            null, null, null, sourceDirectory: computer.PathOf(".haictor"), refreshSource: () => refreshes++);

        var refused = await sync.SyncOnceAsync();
        Assert.False(refused.Succeeded);
        Assert.NotEqual("", refused.Message);

        new SyncState { Repository = "moi/config", Enabled = false }.Save(computer.PathOf("sync"));
        using var ready = new ConfigSyncViewModel(new FakeGitHubCli { Account = "moi" }, _ => remote, computer.PathOf(".claude"),
            computer.PathOf("sync"), null, null, null, sourceDirectory: computer.PathOf(".haictor"), refreshSource: () => refreshes++);
        var (succeeded, message) = await ready.SyncOnceAsync();
        Assert.True(succeeded, message);
        Assert.Equal(2, refreshes);
        Assert.True(File.Exists(Path.Combine(remote.Directory, "haictor", "HAICtor.md")));
    }
}
