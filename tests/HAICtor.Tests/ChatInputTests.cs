using HAICtor.Core.Activity;
using HAICtor.Core.Chat;
using HAICtor.Core.Chat.Input;
using HAICtor.Core.Diff;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sessions;
using HAICtor.Core.Transcripts;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

public sealed class ChatInputTests
{
    private static CompletionItem Item(string name, CompletionKind kind = CompletionKind.Command) => new(name, "", kind);

    /// <summary>Git introuvable : l'index des fichiers parcourt le dossier.</summary>
    private static GitProcess NoGit() =>
        new(new FakeProcessRunner(_ => (1, "")), new ExecutableLocator(() => @"C:\vide", _ => false));

    private static (ChatViewModel Chat, ChatInput Input, RecordingConsole Console) Create(TempDirectory temp)
    {
        var console = new RecordingConsole();
        var chat = new ChatViewModel(console, new RecordingResponder());
        var input = new ChatInput(chat, new SlashCommandCatalog(), new ProjectFileIndex(NoGit()));
        var project = Path.Combine(temp.Path, "projet");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "Main.cs"), "");
        input.SetProject(project, Path.Combine(temp.Path, "config"));
        return (chat, input, console);
    }

    /// <summary>Frappe simulée : la zone de texte rappelle la saisie, curseur en fin de texte.</summary>
    private static Task Type(ChatViewModel chat, ChatInput input, string text)
    {
        chat.Draft = text;
        return input.UpdateAsync(text, text.Length);
    }

    [Fact]
    public void Filter_puts_prefixes_first_then_short_names_then_contained_text()
    {
        var items = new[] { Item("/review"), Item("/plugin:revue"), Item("/preview"), Item("/help"), Item("/Rewind") };

        Assert.Equal(["/review", "/Rewind", "/plugin:revue", "/preview"], CompletionFilter.Filter(items, "re").Select(i => i.Name));
        Assert.Equal(["src/", "src/Main.cs"],
            CompletionFilter.Filter([Item("src/", CompletionKind.Folder), Item("src/Main.cs", CompletionKind.File), Item("doc/x.md", CompletionKind.File)], "src").Select(i => i.Name));
        Assert.Equal("Main.cs", Item("src/Main.cs", CompletionKind.File).ShortName);
        Assert.Equal(5, CompletionFilter.Filter(items, "").Count);
    }

    [Theory]
    [InlineData("/he", 3, TriggerKind.Command, 0, "he")]
    [InlineData("/", 1, TriggerKind.Command, 0, "")]
    [InlineData("voir @sr", 8, TriggerKind.Mention, 5, "sr")]
    [InlineData("voir @\"src/Ma", 13, TriggerKind.Mention, 5, "src/Ma")]
    [InlineData("@doc suite", 4, TriggerKind.Mention, 0, "doc")]
    public void Trigger_is_found_under_the_caret(string text, int caret, TriggerKind kind, int start, string query)
    {
        var trigger = CompletionTrigger.Find(text, caret);

        Assert.Equal((kind, start, query), (trigger!.Value.Kind, trigger.Value.Start, trigger.Value.Query));
    }

    [Theory]
    [InlineData("/help suite", 11)]
    [InlineData("a/b", 3)]
    [InlineData("mail@exemple", 12)]
    [InlineData("voir @\"src/Main.cs\"", 19)]
    [InlineData("voir @src ", 10)]
    public void No_trigger_outside_a_command_or_a_mention(string text, int caret) =>
        Assert.Null(CompletionTrigger.Find(text, caret));

    [Fact]
    public void Replacement_keeps_the_rest_of_the_text_and_puts_the_caret_after()
    {
        var trigger = CompletionTrigger.Find("voir @sr puis", 8)!.Value;

        Assert.Equal(("voir @\"src/\" puis", 13), trigger.Replace("voir @sr puis", "@\"src/\" "));
    }

    [Fact]
    public void History_goes_back_from_the_latest_message_and_returns_to_the_draft()
    {
        var messages = new List<string> { "un", "deux", "un", "  " };
        var history = new PromptHistory(() => messages);

        Assert.Equal(["un", "deux"], history.Distinct());
        Assert.Equal("un", history.Previous("brouillon"));
        Assert.Equal("deux", history.Previous("ignoré"));
        Assert.Null(history.Previous("ignoré"));
        Assert.Equal("un", history.Next());
        Assert.Equal("brouillon", history.Next());
        Assert.False(history.IsBrowsing);
        Assert.Null(history.Next());
    }

    [Fact]
    public void Commands_and_skills_are_read_from_the_project_the_user_and_enabled_plugins()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        Write(project, @".claude\commands\deployer.md", "---\ndescription: Déployer le site\n---\nCorps");
        Write(project, @".claude\commands\outils\nettoyer.md", "# Nettoyer le dépôt\n\nCorps");
        Write(config, @"skills\revue\SKILL.md", "---\nname: revue-code\ndescription: 'Relire l''état du code'\n---\n");
        Write(config, @"skills\cache\SKILL.md", "---\nname: cache\ndescription: Interne\nuser-invocable: false\n---\n");
        var plugin = Path.Combine(temp.Path, "plugins", "outils");
        var disabled = Path.Combine(temp.Path, "plugins", "eteint");
        Write(plugin, @"skills\notes\SKILL.md", "---\nname: notes\ndescription: Prendre des notes\n---\n");
        Write(plugin, @"commands\publier.md", "---\ndescription: \"Publier\"\n---\n");
        Write(disabled, @"commands\rien.md", "---\ndescription: Rien\n---\n");
        Write(config, @"plugins\installed_plugins.json", $$$"""
            {"version":2,"plugins":{
              "outils@jbr":[{"scope":"user","installPath":{{{Json(plugin)}}}}],
              "eteint@jbr":[{"scope":"user","installPath":{{{Json(disabled)}}}}]}}
            """);
        Write(config, "settings.json", """{"enabledPlugins":{"outils@jbr":true,"eteint@jbr":true}}""");
        Write(project, @".claude\settings.local.json", """{"enabledPlugins":{"eteint@jbr":false}}""");

        var items = SlashCommandCatalog.Read(config, project).ToDictionary(item => item.Name);

        Assert.Equal(["/deployer", "/nettoyer", "/revue-code", "/outils:publier", "/outils:notes"], items.Keys);
        Assert.Equal("Déployer le site", items["/deployer"].Description);
        Assert.Equal("Nettoyer le dépôt", items["/nettoyer"].Description);
        Assert.Equal(("Relire l'état du code", CompletionKind.Skill), (items["/revue-code"].Description, items["/revue-code"].Kind));
        Assert.Equal("Publier", items["/outils:publier"].Description);
    }

    [Fact]
    public async Task Project_files_without_git_skip_build_folders()
    {
        using var temp = new TempDirectory();
        Write(temp.Path, @"src\App\Main.cs", "");
        Write(temp.Path, @"src\App\bin\Debug\App.dll", "");
        Write(temp.Path, @"node_modules\x\index.js", "");
        Write(temp.Path, "README.md", "");

        var items = await new ProjectFileIndex(NoGit()).GetAsync(temp.Path);

        Assert.Equal(["README.md", "src/", "src/App/", "src/App/Main.cs"], items.Select(item => item.Name));
        Assert.Equal(CompletionKind.Folder, items[1].Kind);
    }

    [Fact]
    public async Task Project_files_come_from_git_with_their_folders()
    {
        using var temp = new TempDirectory();
        var runner = new FakeProcessRunner(_ => (0, "src/App/Main.cs\0README.md\0"));
        var git = new GitProcess(runner, new ExecutableLocator(() => @"C:\bin", path => path == @"C:\bin\git.exe"));

        var items = await new ProjectFileIndex(git).GetAsync(temp.Path);

        Assert.Equal(["README.md", "src/", "src/App/", "src/App/Main.cs"], items.Select(item => item.Name));
        Assert.Contains("ls-files --cached --others --exclude-standard -z", Assert.Single(runner.Requests).Arguments);
    }

    [Fact]
    public async Task Slash_opens_the_command_list_and_enter_inserts_the_command()
    {
        using var temp = new TempDirectory();
        var (chat, input, console) = Create(temp);

        await Type(chat, input, "/co");
        Assert.True(input.Completion.IsOpen);
        Assert.Equal("/compact", input.Completion.Selected!.Name);
        Assert.True(input.HandleKey(InputKey.Down, chat.Draft, 3).Handled);
        Assert.Equal(1, input.Completion.SelectedIndex);
        input.HandleKey(InputKey.Up, chat.Draft, 3);

        Assert.Equal(new InputKeyResult(true, 9), input.HandleKey(InputKey.Enter, chat.Draft, 3));
        Assert.Equal("/compact ", chat.Draft);
        Assert.False(input.Completion.IsOpen);
        Assert.Empty(console.Sent);

        await input.UpdateAsync(chat.Draft, 9);
        Assert.False(input.Completion.IsOpen);
    }

    [Fact]
    public async Task Mention_inserts_the_quoted_path_and_escape_closes_until_the_word_changes()
    {
        using var temp = new TempDirectory();
        var (chat, input, _) = Create(temp);

        await Type(chat, input, "voir @Ma");
        Assert.Equal("src/Main.cs", input.Completion.Selected!.Name);
        Assert.Equal(20, input.HandleKey(InputKey.Tab, chat.Draft, 8).Caret);
        Assert.Equal("voir @\"src/Main.cs\" ", chat.Draft);

        await Type(chat, input, "voir @s");
        Assert.True(input.HandleKey(InputKey.Escape, chat.Draft, 7).Handled);
        await Type(chat, input, "voir @sr");
        Assert.False(input.Completion.IsOpen);
        await Type(chat, input, "voir @sr ");
        await Type(chat, input, "voir @sr @s");
        Assert.True(input.Completion.IsOpen);
    }

    [Fact]
    public async Task Arrows_recall_sent_messages_and_ctrl_r_searches_them()
    {
        using var temp = new TempDirectory();
        var (chat, input, _) = Create(temp);
        chat.Apply(Entries(Prompt("première demande", 1), Prompt("voir le plan\n@\"C:\\plan.pdf\"", 2)), restarted: true);
        await Type(chat, input, "brouillon");

        Assert.Equal(new InputKeyResult(true, 0), input.HandleKey(InputKey.Up, chat.Draft, 9));
        Assert.Equal(("voir le plan", @"C:\plan.pdf"), (chat.Draft, Assert.Single(chat.Attachments).Path));
        await input.UpdateAsync(chat.Draft, 0);
        input.HandleKey(InputKey.Up, chat.Draft, 0);
        Assert.Equal("première demande", chat.Draft);
        Assert.Empty(chat.Attachments);
        input.HandleKey(InputKey.Down, chat.Draft, chat.Draft.Length);
        input.HandleKey(InputKey.Down, chat.Draft, chat.Draft.Length);
        Assert.Equal("brouillon", chat.Draft);
        Assert.False(input.HandleKey(InputKey.Down, chat.Draft, 9).Handled);
        // Curseur sous la première ligne : la flèche reste à la zone de texte.
        Assert.False(input.HandleKey(InputKey.Up, "a\nb", 3).Handled);

        await Type(chat, input, "");
        Assert.True(input.HandleKey(InputKey.Search, "", 0).Handled);
        await Type(chat, input, "prem");
        Assert.Equal("première demande", Assert.Single(input.Completion.Items).Name);
        input.HandleKey(InputKey.Enter, chat.Draft, 4);
        Assert.Equal("première demande", chat.Draft);
        Assert.False(input.Completion.IsOpen);
    }

    [Fact]
    public void Escape_interrupts_a_running_turn_and_shift_tab_cycles_the_permission_mode()
    {
        using var temp = new TempDirectory();
        var (chat, input, console) = Create(temp);

        Assert.False(input.HandleKey(InputKey.Escape, "", 0).Handled);
        Assert.False(input.HandleKey(InputKey.ShiftTab, "", 0).Handled);

        chat.ApplyRelay(new HookSnapshot(SessionState.Running, null, false), []);
        Assert.True(input.HandleKey(InputKey.Escape, "", 0).Handled);
        Assert.Equal((ChatViewModel.Escape, false), Assert.Single(console.Sent));

        input.Controls = new SessionControls(console, new SessionOptions { PermissionMode = PermissionMode.Auto });
        Assert.True(input.HandleKey(InputKey.ShiftTab, "", 0).Handled);
        Assert.Equal(PermissionMode.Manual, input.Controls.PermissionMode);
        Assert.Equal(PermissionMode.AcceptEdits, PermissionModes.Next(PermissionMode.Manual));
    }

    [Fact]
    public void Message_ending_with_a_mention_keeps_its_final_space()
    {
        Assert.Equal("voir @\"src/Main.cs\" ", ChatMessage.Compose("voir @\"src/Main.cs\"", []));
        Assert.Equal("dit \"oui\"", ChatMessage.Compose("dit \"oui\"", []));
    }

    private static IReadOnlyList<TranscriptEntry> Entries(params string[] lines) =>
        lines.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList();

    private static string Json(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    private static void Write(string root, string relative, string content)
    {
        var file = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
