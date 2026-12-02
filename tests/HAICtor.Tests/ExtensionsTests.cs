using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using HAICtor.Core.Extensions;
using HAICtor.Core.Localization;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Settings;
using HAICtor.Core.Sync;
using HAICtor.Extensions;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>Claude Code simulé : réponses aux listes, lignes de commande reçues.</summary>
internal sealed class FakeClaudeExtensions(string plugins, string connectors) : IClaudeExtensions
{
    public List<string> Calls { get; } = [];

    public bool IsAvailable => true;

    public Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellation = default)
    {
        var line = string.Join(' ', arguments);
        Calls.Add(line);
        if (arguments.SequenceEqual(ClaudeExtensions.ListPlugins))
            return Task.FromResult(new ProcessResult(0, plugins));
        if (arguments.SequenceEqual(ClaudeExtensions.ListConnectors))
            return Task.FromResult(new ProcessResult(0, connectors));
        return Task.FromResult(line.Contains("fail") ? new ProcessResult(1, "", "Plugin introuvable") : new ProcessResult(0, ""));
    }
}

public class ExtensionsTests
{
    private const string Connectors = """
        Checking MCP server health...

        claude.ai ClickUp: https://mcp.clickup.com/mcp - ✔ Connected
        claude.ai Gmail: https://gmail.mcp.claude.com/mcp - ! Needs authentication
        local-docs: npx -y docs-server --port 3000 - ✘ Failed to connect
        """;

    private static string Plugins(string installPath) => $$"""
        {"installed":[{"id":"outils@jbr","version":"1.0.14","scope":"user","enabled":false,"installPath":{{System.Text.Json.JsonSerializer.Serialize(installPath)}}}],
         "available":[{"pluginId":"outils@jbr","name":"outils"},{"pluginId":"docs@ia-plugins","name":"docs","marketplaceName":"ia-plugins","description":"Notices"}]}
        """;

    /// <summary>Dossier de config avec un skill personnel, plugin installé avec un skill et sa description.</summary>
    private static (string Config, string Plugin) Disk(TempDirectory temp)
    {
        var config = Path.Combine(temp.Path, "config");
        var plugin = Path.Combine(temp.Path, "plugin");
        Directory.CreateDirectory(Path.Combine(config, "skills", "perso"));
        File.WriteAllText(Path.Combine(config, "skills", "perso", "SKILL.md"), "---\nname: perso\ndescription: Mon skill\n---\n");
        Directory.CreateDirectory(Path.Combine(plugin, "skills", "regles"));
        File.WriteAllText(Path.Combine(plugin, "skills", "regles", "SKILL.md"), "---\nname: regles\ndescription: Règles\n---\n");
        Directory.CreateDirectory(Path.Combine(plugin, ".claude-plugin"));
        File.WriteAllText(Path.Combine(plugin, ".claude-plugin", "plugin.json"), """{"name":"outils","description":"Outils de Jean"}""");
        return (config, plugin);
    }

    [Fact]
    public void Parse_PluginsAndConnectors_FromTheClaudeOutput()
    {
        using var temp = new TempDirectory();
        var (_, plugin) = Disk(temp);
        var plugins = ClaudeExtensions.ParsePlugins(Plugins(plugin));
        Assert.Equal(["outils@jbr", "docs@ia-plugins"], plugins.Select(p => p.Id));
        Assert.Equal(new PluginInfo("outils@jbr", "outils", "jbr", "Outils de Jean", true, false, "1.0.14", "user", plugin), plugins[0]);
        Assert.Equal(("ia-plugins", "Notices", false), (plugins[1].Marketplace, plugins[1].Description, plugins[1].IsInstalled));
        Assert.Empty(ClaudeExtensions.ParsePlugins("Error: not logged in"));

        var connectors = ClaudeExtensions.ParseConnectors(Connectors);
        Assert.Equal([ConnectorState.Connected, ConnectorState.NeedsAuthentication, ConnectorState.Failed], connectors.Select(c => c.State));
        Assert.Equal(("local-docs", "npx -y docs-server --port 3000", false), (connectors[2].Name, connectors[2].Target, connectors[2].IsClaudeAi));
        Assert.True(connectors[0].IsClaudeAi);

        Assert.Equal(["npx", "-y", "C:\\Mes outils\\srv.js", "--x"], CommandLine.Split("npx -y \"C:\\Mes outils\\srv.js\"  --x"));
    }

    [Fact]
    public async Task Actions_RunTheClaudeCommands_AndReload()
    {
        using var temp = new TempDirectory();
        var (config, plugin) = Disk(temp);
        var claude = new FakeClaudeExtensions(Plugins(plugin), Connectors);
        var dialogs = new ScriptedDialogs();
        var opened = new List<string>();
        ConnectorForm? form = new("docs", ConnectorTransport.Stdio, "npx -y \"docs server\"");
        var model = new ExtensionsViewModel(claude, dialogs, () => form, opened.Add, config);

        model.ShowAvailable = true;
        await model.ActivateAsync();
        await model.ActivateAsync();
        Assert.Equal(2, claude.Calls.Count);
        Assert.Equal(["outils", "docs"], model.Plugins.Select(row => row.Name));
        Assert.Equal(["outils:regles", "perso"], model.Skills.Select(row => row.Name));
        Assert.Equal("outils (disabled)", model.Skills[0].Origin);
        Assert.Equal(["local-docs", "ClickUp", "Gmail"], model.Connectors.Select(row => row.Name));

        model.Filter = "notices";
        Assert.Equal(["docs"], model.Plugins.Select(row => row.Name));
        model.ShowAvailable = false;
        Assert.Empty(model.Plugins);
        model.Filter = "";

        claude.Calls.Clear();
        model.Plugins[0].IsEnabled = true;
        Idle(model);
        dialogs.Answers.Enqueue(false);
        model.SelectedPlugin = model.Plugins[0];
        model.UninstallCommand.Execute(null);
        Idle(model);
        dialogs.Answers.Enqueue("owner/fail");
        model.AddMarketplaceCommand.Execute(null);
        Idle(model);
        model.AddConnectorCommand.Execute(null);
        Idle(model);
        model.SelectedConnector = model.Connectors[1];
        Assert.False(model.CanRemoveConnector);
        model.SelectedSkill = model.Skills[1];
        model.OpenSkillFolderCommand.Execute(null);
        model.ManageClaudeAiConnectorsCommand.Execute(null);

        Assert.Equal("plugin enable outils@jbr --scope user", claude.Calls[0]);
        Assert.Contains("plugin marketplace add owner/fail", claude.Calls);
        Assert.Contains("mcp add --scope user docs -- npx -y docs server", claude.Calls);
        Assert.DoesNotContain(claude.Calls, call => call.StartsWith("plugin uninstall"));
        Assert.Equal(["Plugin introuvable"], dialogs.Errors);
        Assert.Equal([Path.Combine(config, "skills", "perso"), ExtensionsViewModel.ClaudeAiConnectorsUrl], opened);
    }

    /// <summary>Attend la fin de la relecture lancée par une commande (lecture des skills hors du fil appelant).</summary>
    private static void Idle(ExtensionsViewModel model) => Assert.True(SpinWait.SpinUntil(() => !model.IsBusy, 5000));

    [Fact]
    public async Task ExtensionsTab_RendersDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var (config, plugin) = Disk(temp);
        var model = new ExtensionsViewModel(new FakeClaudeExtensions(Plugins(plugin), Connectors), new ScriptedDialogs(), () => null, _ => { }, config);
        await model.LoadAsync();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                model.Section = ExtensionSection.Connectors;
                var host = new Border { Child = new ExtensionsView(model), Padding = new Thickness(16) };
                host.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                host.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                var png = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") is { } dir ? Path.Combine(dir, "settings_extensions_dark.png") : null;
                var bitmap = UiThread.Render(host, 860, 500, png);

                Assert.True(UiThread.Luminance(bitmap, 850, 490) < 80, "le fond doit être sombre");
                var texts = ChatViewRenderTests.Descendants<TextBlock>(host).Select(text => text.Text).ToList();
                Assert.Contains("Connecté", texts);
                Assert.Contains("Connexion à faire", texts);
                Assert.Contains(ChatViewRenderTests.Descendants<Button>(host), button => Equals(button.Content, "Gérer les connecteurs claude.ai"));
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
