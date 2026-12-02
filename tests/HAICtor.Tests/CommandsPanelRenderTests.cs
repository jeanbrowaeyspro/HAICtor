using System.Windows.Controls;
using HAICtor.Core.Chat;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Core.Transcripts;
using HAICtor.Panels;
using HAICtor.Theming;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Rendu hors écran de l'onglet Commandes, en thème sombre et en français : liste, détail.</summary>
public sealed class CommandsPanelRenderTests
{
    [Fact]
    public void Panel_RendersCommandsDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var panel = new CommandsPanel();
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");

                // Sans session : texte d'attente.
                UiThread.Render(host, 420, 500);
                Assert.Contains("Aucune commande dans cette session.", SubagentsPanelRenderTests.VisibleTexts(host));

                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.Apply(new[]
                {
                    Prompt("Liste les fichiers du dossier", 1),
                    Assistant("tool_use", 100, 2, blocks: ToolUse("t1", "Bash", new { command = "dir" })),
                    ToolResult("t1", seconds: 3, text: "a.txt"),
                    Assistant("tool_use", 100, 4, blocks: [TextBlock("Puis :"), ToolUse("t2", "Read", new { file_path = "a.txt" })]),
                }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
                panel.Chat = chat;
                chat.Commands[0].IsExpanded = true;

                var image = UiThread.Render(host, 420, 500, Path.Combine(captures, "commands_dark.png"));
                Assert.True(UiThread.Luminance(image, 410, 490) < 80, "le fond doit être sombre");
                var texts = SubagentsPanelRenderTests.VisibleTexts(host);
                Assert.Contains("Bash", texts);
                Assert.Contains("dir", texts);
                Assert.Contains("Résultat", texts);
                Assert.Contains("Read", texts);
                Assert.DoesNotContain("Aucune commande dans cette session.", texts);

                // Sans session affichée : texte d'attente.
                panel.Chat = null;
                UiThread.Render(host, 420, 500);
                Assert.Contains("Aucune commande dans cette session.", SubagentsPanelRenderTests.VisibleTexts(host));
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    /// <summary>Image PNG de 2 × 2 pixels, en base64.</summary>
    private static string Png()
    {
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Gray8, null,
            new byte[] { 0, 255, 255, 0 }, 2);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }

    [Fact]
    public void Mcp_results_are_shown_as_a_table_a_tree_and_images()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var panel = new CommandsPanel();
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");
                var chat = new ChatViewModel(new RecordingConsole(), new RecordingResponder());
                chat.Apply(new[]
                {
                    Assistant("tool_use", 100, 1, blocks: ToolUse("t1", "mcp__codesys__arbre", new { })),
                    ToolResult("t1", seconds: 2, text: """{"objets":[{"nom":"PLC_PRG","type":"POU"},{"nom":"GVL","type":"GVL","taille":3}]}"""),
                    Assistant("tool_use", 100, 3, blocks: ToolUse("t2", "mcp__codesys__etat", new { })),
                    ToolResult("t2", seconds: 4, text: """{"projet":"Ligne","connecte":true,"taches":{"MainTask":10}}"""),
                    Assistant("tool_use", 100, 5, blocks: ToolUse("t3", "mcp__chrome__capture", new { })),
                    ToolResult("t3", seconds: 6, blocks: [new { type = "image", source = new { type = "base64", media_type = "image/png", data = Png() } }]),
                    // Même JSON hors MCP : texte seul.
                    Assistant("tool_use", 100, 7, blocks: ToolUse("t4", "Bash", new { command = "cat a.json" })),
                    ToolResult("t4", seconds: 8, text: """[{"a":1}]"""),
                }.SelectMany(line => TranscriptEntries.Parse(line, mainConversation: true)).ToList(), restarted: true);
                panel.Chat = chat;
                foreach (var command in chat.Commands)
                    command.IsExpanded = true;

                UiThread.Render(host, 520, 1400, Path.Combine(captures, "commands_mcp.png"));
                var grid = Assert.Single(ChatViewRenderTests.Descendants<DataGrid>(host), table => table.Visibility == System.Windows.Visibility.Visible);
                Assert.Equal(["nom", "type", "taille"], grid.Columns.Select(column => (string)column.Header));
                Assert.Equal(2, grid.Items.Count);
                var tree = Assert.Single(ChatViewRenderTests.Descendants<TreeView>(host), view => view.Visibility == System.Windows.Visibility.Visible);
                Assert.Equal(["projet", "connecte", "taches"], tree.Items.Cast<JsonTreeNode>().Select(node => node.Name));
                Assert.Single(ChatViewRenderTests.Descendants<Image>(host), image => image.Visibility == System.Windows.Visibility.Visible);
                Assert.False(chat.Commands[3].HasResultView);

                // Texte brut au choix : le tableau disparaît.
                chat.Commands[0].ToggleRawCommand.Execute(null);
                UiThread.Render(host, 520, 1400);
                Assert.DoesNotContain(ChatViewRenderTests.Descendants<DataGrid>(host), table => table.Visibility == System.Windows.Visibility.Visible);
                Assert.Contains("Afficher en tableau ou en arbre", SubagentsPanelRenderTests.VisibleTexts(host));
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
