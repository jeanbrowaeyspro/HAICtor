using System.Windows.Controls;
using HAICtor.Core.Chat;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Localization;
using HAICtor.Core.Relay;
using HAICtor.Core.Settings;
using HAICtor.Dialogs;
using HAICtor.Theming;

namespace HAICtor.Tests;

public sealed class PermissionsEditorTests
{
    private const string Suggestions =
        """[{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"npm test:*"}],"behavior":"allow","destination":"localSettings"}]""";

    [Fact]
    public void Lists_are_written_without_touching_the_other_settings()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Path, "settings.json");
        File.WriteAllText(file, "{\r\n  \"model\": \"opus\",\r\n  \"permissions\": {\r\n    \"defaultMode\": \"plan\",\r\n    \"deny\": [\"Read(.env)\"]\r\n  },\r\n  \"theme\": \"dark\"\r\n}\r\n");

        new PermissionLists(["Bash(git status)", "Read(C:\\Données\\**)"], [], [], ["D:\\Projets"]).Write(file);
        var text = File.ReadAllText(file);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
        Assert.True(text.IndexOf("\"model\"") < text.IndexOf("\"permissions\"") && text.IndexOf("\"permissions\"") < text.IndexOf("\"theme\""));
        Assert.Contains("\"defaultMode\": \"plan\"", text);
        Assert.Contains("Données", text);
        Assert.DoesNotContain("\"deny\"", text);
        var read = PermissionLists.Read(file);
        Assert.Equal(["Bash(git status)", "Read(C:\\Données\\**)"], read.Allow);
        Assert.Equal(["D:\\Projets"], read.Directories);

        // Plus aucune liste ni autre réglage de permissions : la clé disparaît. Fichier neuf : créé, en LF.
        File.WriteAllText(file, """{"permissions":{"allow":["Read"]}}""");
        PermissionLists.Empty.Write(file);
        Assert.DoesNotContain("permissions", File.ReadAllText(file));
        var created = Path.Combine(temp.Path, "projet", ".claude", "settings.local.json");
        new PermissionLists(["WebSearch"], [], [], []).Write(created);
        Assert.DoesNotContain("\r", File.ReadAllText(created));

        // Fichier qui n'est pas du JSON : jamais écrasé.
        File.WriteAllText(file, "{ cassé");
        Assert.Throws<InvalidDataException>(() => PermissionLists.Empty.Write(file));
        Assert.Equal("{ cassé", File.ReadAllText(file));
    }

    [Fact]
    public void Proposed_rule_goes_to_the_local_allow_list_and_decides_the_answer()
    {
        using var temp = new TempDirectory();
        var config = Path.Combine(temp.Path, "config");
        var project = Path.Combine(temp.Path, "projet");
        new PermissionLists([], [], ["Bash(rm:*)"], []).Write(Path.Combine(config, "settings.json"));

        Assert.Equal("Bash(npm test:*)", PermissionsEditor.SuggestedRule(Suggestions));
        Assert.Equal("WebSearch", PermissionsEditor.SuggestedRule("""[{"type":"addRules","rules":[{"toolName":"WebSearch"}]}]"""));
        Assert.Null(PermissionsEditor.SuggestedRule("""[{"type":"addDirectories","directories":["D:\\"]}]"""));
        Assert.Null(PermissionsEditor.SuggestedRule(null));

        var editor = new PermissionsEditor(config, project);
        Assert.Equal(3, editor.Files.Count);
        editor.Propose("Bash(npm test:*)");
        editor.Propose("Bash(npm test:*)");
        editor.Propose("Bash(rm:*)");
        Assert.Equal("Bash(npm test:*)", editor.Files[2].Allow);
        Assert.Equal(PermissionChoice.Allow, editor.DecisionFor("Bash(npm test:*)"));
        Assert.Equal(PermissionChoice.Deny, editor.DecisionFor("Bash(rm:*)"));
        Assert.Null(editor.DecisionFor("Read"));
        editor.Save();
        Assert.False(File.Exists(Path.Combine(project, ".claude", "settings.json")));
        Assert.Equal(["Bash(npm test:*)"], PermissionLists.Read(Path.Combine(project, ".claude", "settings.local.json")).Allow);

        // Depuis la carte : règle gardée, la demande est autorisée. Annulé : la carte attend toujours.
        var dialogs = new ScriptedDialogs();
        var responder = new RecordingResponder();
        var request = new RelayPermission("p1", DateTimeOffset.Now, 1, "Bash", null, """{"command":"npm test"}""", Suggestions);
        var answered = new List<ChatPermissionItem>();
        var card = new ChatPermissionItem(request, responder, answered.Add, () => { },
            rule => PermissionsEditor.Edit(dialogs, config, project, rule));
        Assert.True(card.CanEditRules);
        dialogs.Answers.Enqueue(null);
        card.EditRulesCommand.Execute(null);
        Assert.Empty(responder.Calls);
        dialogs.Answers.Enqueue((Action<PermissionsEditor>)(e => e.Files[1].Deny = "Bash(npm test:*)"));
        card.EditRulesCommand.Execute(null);
        Assert.Equal([("p1", (PermissionChoice?)PermissionChoice.Deny)], responder.Calls);
        Assert.Single(answered);
        Assert.False(new ChatPermissionItem(request, responder, _ => { }, () => { }).CanEditRules);
    }

    [Fact]
    public void Editor_renders_dark_and_french()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        new PermissionLists(["Bash(git status)", "Read(./docs/**)"], ["WebFetch"], ["Read(.env)"], ["D:\\Projets"])
            .Write(Path.Combine(temp.Path, "projet", ".claude", "settings.local.json"));

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var editor = new PermissionsEditor(Path.Combine(temp.Path, "config"), Path.Combine(temp.Path, "projet"));
                var host = new Border { Child = PermissionsContent.Create(editor), Padding = new System.Windows.Thickness(12) };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                UiThread.Render(host, 800, 560, Path.Combine(captures, "permissions_editor.png"));
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("Règles autorisées", texts);
                Assert.Contains("Dossiers supplémentaires", texts);
                Assert.Contains("Réglages locaux (ce poste)", texts);
                var boxes = ChatViewRenderTests.Descendants<TextBox>(host).Where(box => box.AcceptsReturn).ToList();
                Assert.Contains(boxes, box => box.Text == "Bash(git status)\nRead(./docs/**)");

                boxes.First(box => box.Text == "WebFetch").Text = "WebFetch\nWebSearch";
                Assert.Equal(["WebFetch", "WebSearch"], editor.Files[2].Lists.Ask);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
