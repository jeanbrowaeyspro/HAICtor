using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;
using HAICtor.Core.Sync;

namespace HAICtor.Tests;

/// <summary>Actions rapides : commandes personnalisées lues, écrites et envoyées.</summary>
public sealed class CustomCommandsTests
{
    [Fact]
    public async Task Saved_command_is_read_back_and_renamed_without_overwriting()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        var personal = CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, project)!;
        var local = CustomCommands.FolderOf(CustomCommandOrigin.Project, config, project)!;

        var file = CustomCommands.Write(personal, "publier-essai", "Fusionne : puis publie", "Vérifie les branches.\r\nPuis publie.", null, null);
        CustomCommands.Write(local, "tests", "Lance les tests", "dotnet test", null, null);
        Assert.StartsWith("---" + Environment.NewLine + "description: 'Fusionne : puis publie'" + Environment.NewLine
            + "disable-model-invocation: true", File.ReadAllText(file));

        var commands = CustomCommands.Read(config, project);
        Assert.Equal(["/publier-essai", "/tests"], commands.Select(command => command.Invocation));
        Assert.Equal([CustomCommandOrigin.Personal, CustomCommandOrigin.Project], commands.Select(command => command.Origin));
        var saved = commands[0];
        Assert.Equal("Fusionne : puis publie", saved.Description);
        Assert.Equal("Vérifie les branches.\nPuis publie.", CustomCommands.Instructions(saved));

        // Nom déjà pris : rien n'est écrasé. Renommée : l'ancien fichier disparaît, l'en-tête reste.
        Assert.Throws<InvalidOperationException>(() => CustomCommands.Write(personal, "publier-essai", "x", "y", null, null));
        Assert.Throws<ArgumentException>(() => CustomCommands.Write(personal, "Publier Essai", "x", "y", null, null));
        var renamed = CustomCommands.Write(personal, "publier", "Publie", "Publie.", saved.File, saved.File);
        Assert.False(File.Exists(file));
        Assert.Contains("disable-model-invocation: true", File.ReadAllText(renamed));

        // Formulaire : le nom n'est pris qu'à l'emplacement choisi.
        var manager = new CustomCommandManager(config, project, null, File.Delete);
        Assert.Equal("A command with this name already exists here.",
            (await new CustomCommandForm("Texte") { Name = "tests", Location = CommandLocation.Project }.SaveAsync(manager)).Message);
        Assert.True((await new CustomCommandForm("Texte") { Name = "tests" }.SaveAsync(manager)).Succeeded);
    }

    [Fact]
    public async Task Command_moves_to_a_writable_plugin_and_back()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var clone = new FolderRepository(Path.Combine(temp.Path, "clone"));
        // Le plugin installé est le dossier du plugin dans la copie de travail : ce qui est publié s'y lit aussitôt.
        var install = Path.Combine(clone.Directory, "outils");
        // État publié du dépôt, remis en place à la main là où git annulerait les changements.
        void Published()
        {
            Directory.CreateDirectory(Path.Combine(install, ".claude-plugin"));
            Directory.CreateDirectory(Path.Combine(install, "commands"));
            Directory.CreateDirectory(Path.Combine(clone.Directory, ".claude-plugin"));
            File.WriteAllText(Path.Combine(clone.Directory, ".claude-plugin", "marketplace.json"),
                """{ "plugins": [ { "name": "outils", "source": "./outils", "version": "1.0.4" } ] }""");
            File.WriteAllText(Path.Combine(install, ".claude-plugin", "plugin.json"), """{ "name": "outils", "version": "1.0.4" }""");
            File.Delete(Path.Combine(install, "commands", "publier.md"));
        }
        Published();
        Directory.CreateDirectory(Path.Combine(config, "plugins"));
        File.WriteAllText(Path.Combine(config, "settings.json"), """{ "enabledPlugins": { "outils@jbr": true } }""");
        File.WriteAllText(Path.Combine(config, "plugins", "known_marketplaces.json"),
            """{ "jbr": { "source": { "source": "github", "repo": "octo/plugins" } } }""");
        File.WriteAllText(Path.Combine(config, "plugins", "installed_plugins.json"),
            "{ \"plugins\": { \"outils@jbr\": [ { \"installPath\": " + System.Text.Json.JsonSerializer.Serialize(install) + " } ] } }");
        var github = new FakeGitHubCli { Account = "octo", Pushable = { "octo/plugins" } };
        var claude = new FakeClaudeExtensions("", "");
        var manager = new CustomCommandManager(config, null, new PluginRepository(github, (_, _) => clone, claude), File.Delete);
        await manager.LoadTargetsAsync();
        var plugin = Assert.Single(manager.Locations, location => location.Plugin is not null);

        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, null)!, "publier", "Publie", "Publie.", null, null);
        var personal = Assert.Single(manager.Read());

        // Envoi refusé : la commande reste personnelle.
        clone.PublishResult = RepositoryResult.Failed("refusé");
        Assert.False((await manager.MoveAsync(personal, plugin)).Succeeded);
        Assert.True(File.Exists(personal.File));
        Assert.Equal(1, clone.Discards);
        Published();

        clone.PublishResult = RepositoryResult.Ok;
        var moved = await manager.MoveAsync(personal, plugin);
        Assert.Contains("/outils:publier", moved.Message);
        Assert.False(File.Exists(personal.File));
        Assert.Contains("\"1.0.5\"", File.ReadAllText(Path.Combine(install, ".claude-plugin", "plugin.json")));
        Assert.Contains("\"1.0.5\"", File.ReadAllText(Path.Combine(clone.Directory, ".claude-plugin", "marketplace.json")));
        Assert.Contains("plugin update outils@jbr", claude.Calls);
        var inPlugin = Assert.Single(manager.Read());
        Assert.True(inPlugin.IsEditable);

        // Retour en personnelle, nom déjà pris refusé sans rien retirer du plugin.
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, null)!, "publier", "Autre", "Autre.", null, null);
        Assert.Equal("A command with this name already exists here.", (await manager.MoveAsync(inPlugin, CommandLocation.Personal)).Message);
        Assert.True(File.Exists(inPlugin.File));
        File.Delete(Path.Combine(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, null)!, "publier.md"));
        Assert.True((await manager.MoveAsync(inPlugin, CommandLocation.Personal)).Succeeded);
        Assert.False(File.Exists(inPlugin.File));
        Assert.Equal("/publier", Assert.Single(manager.Read()).Invocation);
    }

    [Fact]
    public async Task Command_is_sent_from_an_empty_input_or_put_before_the_text()
    {
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        chat.ApplyRelay(new HookSnapshot(SessionState.Idle, null, false), []);

        await chat.RunCommandAsync("/publier");
        Assert.Contains(console.Sent, sent => sent.Text.Contains("/publier"));
        Assert.Equal("", chat.Draft);

        chat.Draft = "sur la branche main";
        chat.InsertCommand("/publier");
        Assert.Equal("/publier sur la branche main", chat.Draft);
    }

    [Fact]
    public async Task Clicked_command_empties_an_input_that_contained_only_it()
    {
        var command = new CustomCommand("publier", "Publie", "publier.md", CustomCommandOrigin.Personal);
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        chat.ApplyRelay(new HookSnapshot(SessionState.Idle, null, false), []);
        var menu = new QuickActionsMenu(chat);

        // La saisie ne contient que la commande cliquée : elle part et la saisie est vidée, casse et espaces ignorés.
        chat.Draft = "  /Publier ";
        await menu.RunAsync(command, insertOnly: false);
        Assert.Contains(console.Sent, sent => sent.Text.Contains("/publier"));
        Assert.Equal("", chat.Draft);

        // Un autre brouillon est préservé, la commande part sans y toucher.
        chat.Draft = "sur la branche main";
        await menu.RunAsync(command, insertOnly: false);
        Assert.Equal("sur la branche main", chat.Draft);
        Assert.Equal(2, console.Sent.Count);

        // Maj+clic : la commande reste dans la saisie, rien ne part.
        chat.Draft = "";
        await menu.RunAsync(command, insertOnly: true);
        Assert.Equal("/publier ", chat.Draft);
        Assert.Equal(2, console.Sent.Count);
    }

    [Fact]
    public async Task Clicked_command_empties_the_typed_invocation_in_a_Mistral_session()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, project)!, "publier", "Publie",
            "Vérifie les branches.\nPuis publie.", null, null);

        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        chat.ApplyRelay(new HookSnapshot(SessionState.Idle, null, false), []);
        chat.Input.SetProject(project, config);
        chat.Input.Controls = new SessionControls(console, new SessionOptions()) { Provider = SessionProvider.Mistral };
        var command = Assert.Single(CustomCommands.Read(config, project));
        var menu = new QuickActionsMenu(chat);

        // L'appel tapé dans la saisie part comme le prompt de la commande, et la saisie est vidée.
        chat.Draft = "/publier";
        await menu.RunAsync(command, insertOnly: false);

        var sent = Assert.Single(console.Sent);
        Assert.Equal("Vérifie les branches.\nPuis publie.", sent.Text);
        Assert.Equal("", chat.Draft);
    }

    [Fact]
    public async Task Typed_command_is_expanded_in_a_Mistral_session_only()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, project)!, "publier", "Publie",
            "Vérifie les branches.\nPuis publie.", null, null);
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Project, config, project)!, "tests", "Lance les tests",
            "dotnet test", null, null);

        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        chat.Input.SetProject(project, config);
        chat.Input.Controls = new SessionControls(console, new SessionOptions()) { Provider = SessionProvider.Mistral };

        Assert.Equal("Vérifie les branches.\nPuis publie.", await chat.ExpandCommandAsync("/publier"));
        Assert.Equal("Vérifie les branches.\nPuis publie.\nsur main", await chat.ExpandCommandAsync("/publier sur main"));
        Assert.Equal("dotnet test", await chat.ExpandCommandAsync("/tests"));
        // Commande inconnue ou texte ordinaire : rien ne change.
        Assert.Equal("/inconnue args", await chat.ExpandCommandAsync("/inconnue args"));
        Assert.Equal("texte simple", await chat.ExpandCommandAsync("texte simple"));

        // Session Claude : la commande part telle quelle, c'est Claude Code qui l'interprète.
        chat.Input.Controls = new SessionControls(console, new SessionOptions()) { Provider = SessionProvider.Claude };
        Assert.Equal("/publier sur main", await chat.ExpandCommandAsync("/publier sur main"));
    }

    [Fact]
    public async Task Typed_command_is_sent_expanded_in_a_Mistral_session()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, project)!, "publier", "Publie",
            "Vérifie les branches.\nPuis publie.", null, null);

        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        chat.ApplyRelay(new HookSnapshot(SessionState.Idle, null, false), []);
        chat.Input.SetProject(project, config);
        chat.Input.Controls = new SessionControls(console, new SessionOptions()) { Provider = SessionProvider.Mistral };
        chat.Draft = "/publier sur main";

        await chat.SendAsync();

        var sent = Assert.Single(console.Sent);
        Assert.Equal("Vérifie les branches.\nPuis publie.\nsur main", sent.Text);
        Assert.True(sent.Submit);
        Assert.Equal("", chat.Draft);
    }

    [Fact]
    public async Task Failed_relaunch_gives_back_the_typed_command_not_its_prompt()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        CustomCommands.Write(CustomCommands.FolderOf(CustomCommandOrigin.Personal, config, project)!, "publier", "Publie",
            "Vérifie les branches.", null, null);

        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        chat.Input.SetProject(project, config);
        chat.Input.Controls = SessionControls.Stopped(new SessionOptions(), SessionProvider.Mistral);
        string? relaunched = null;
        chat.End(text =>
        {
            relaunched = text;
            return false;
        });
        chat.Draft = "/publier sur main";

        await chat.SendAsync();

        Assert.Equal("Vérifie les branches.\nsur main", relaunched);
        Assert.Equal("/publier sur main", chat.Draft);
    }
}
