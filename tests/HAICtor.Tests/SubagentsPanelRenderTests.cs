using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Transcripts;
using HAICtor.Core.ViewModels;
using HAICtor.Panels;
using HAICtor.Theming;
using static HAICtor.Tests.TranscriptLines;

namespace HAICtor.Tests;

/// <summary>Rendu hors écran de l'onglet Sous-agents, en thème sombre et en français : liste, puis détail.</summary>
public sealed class SubagentsPanelRenderTests
{
    /// <summary>Textes affichés sous un élément : TextBlock dont aucun parent n'est masqué (hors écran, IsVisible reste faux).</summary>
    internal static List<string> VisibleTexts(DependencyObject parent)
    {
        var texts = new List<string>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement element && element.Visibility != Visibility.Visible)
                continue;
            if (child is TextBlock { Text: { Length: > 0 } text })
                texts.Add(text);
            texts.AddRange(VisibleTexts(child));
        }
        return texts;
    }

    [Fact]
    public void Panel_RendersListAndDetailDarkAndFrench()
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        var transcriptPath = Path.Combine(temp.Path, Guid.NewGuid() + ".jsonl");
        var folder = SubagentFiles.Folder(transcriptPath);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "agent-a1.meta.json"),
            "{\"agentType\":\"general-purpose\",\"description\":\"d\",\"toolUseId\":\"t1\",\"model\":\"opus\"}");
        File.WriteAllLines(Path.Combine(folder, "agent-a1.jsonl"),
        [
            Prompt("Lire le fichier", sidechain: true),
            Assistant("tool_use", 100, seconds: 1, sidechain: true, blocks: ToolUse("r1", "Read", new { file_path = "a.txt" })),
            ToolResult("r1", seconds: 2, text: "contenu", sidechain: true),
            Assistant("end_turn", 100, seconds: 3, sidechain: true, blocks: TextBlock("Terminé : 3 lignes.")),
        ]);

        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var model = new SubagentsPanelViewModel(() => Start.AddSeconds(75));
                model.Show(new TranscriptSnapshot(SessionState.Running, null, null, SessionTranscript.DefaultContextWindow,
                    [
                        new SubagentInfo("t1", "a1", "Lecture du fichier", Start, Start.AddSeconds(3), SubagentState.Completed),
                        new SubagentInfo("t2", null, "Revue du code", Start.AddSeconds(5), null, SubagentState.Running),
                        new SubagentInfo("t3", "a3", "Essai réseau", Start, Start.AddSeconds(9), SubagentState.Failed),
                    ],
                    [
                        new TranscriptTask("1", "Lire les fichiers", null, TranscriptTaskStatus.Completed),
                        new TranscriptTask("2", "Écrire le volet", "Écriture du volet", TranscriptTaskStatus.InProgress),
                        new TranscriptTask("3", "Tester", null, TranscriptTaskStatus.Pending),
                    ]), transcriptPath);
                var panel = new SubagentsPanel { DataContext = model };
                var host = new Border { Child = panel };
                host.SetResourceReference(Border.BackgroundProperty, "HaictorPanelBrush");

                var list = UiThread.Render(host, 340, 500, Path.Combine(captures, "subagents_list_dark.png"));
                Assert.True(UiThread.Luminance(list, 330, 490) < 80, "le fond doit être sombre");
                var texts = VisibleTexts(host);
                // "Terminés" replié : en-tête (flèche, titre, nombre) seulement, sous "En cours".
                Assert.Equal(["En cours", "1", "Revue du code", "En cours", "1:10", "Terminés", "2"], texts.Where(text => text.Any(char.IsLetterOrDigit)).Take(7));
                Assert.DoesNotContain("Lecture du fichier", texts);
                Assert.Contains("Statistiques", texts);

                model.Finished.ToggleCommand.Execute(null);
                UiThread.Render(host, 340, 500, Path.Combine(captures, "subagents_list_expanded_dark.png"));
                texts = VisibleTexts(host);
                Assert.Contains("Lecture du fichier", texts);
                Assert.Contains("Terminé", texts);
                Assert.Contains("Échec", texts);
                Assert.Contains("Statistiques", texts);
                Assert.DoesNotContain("Écrire le volet", texts);
                Assert.DoesNotContain("Aucun sous-agent dans cette session.", texts);
                Assert.DoesNotContain("Aucune tâche.", texts);

                model.Selected = model.Subagents[0];
                UiThread.Render(host, 340, 500, Path.Combine(captures, "subagents_detail_dark.png"));
                texts = VisibleTexts(host);
                Assert.DoesNotContain("Revue du code", texts);
                Assert.Contains("general-purpose - opus", texts);
                Assert.Contains("Consigne", texts);
                Assert.Contains("Lire le fichier", texts);
                Assert.Contains("Read", texts);
                Assert.Contains("Résultat de l'outil", texts);
                Assert.Contains("Terminé : 3 lignes.", texts);

                ((Button)panel.FindName("BackButton")).Command.Execute(null);
                model.Show(null, null);
                UiThread.Render(host, 340, 500);
                texts = VisibleTexts(host);
                Assert.Contains("Aucun sous-agent dans cette session.", texts);
                Assert.DoesNotContain("Aucune tâche.", texts);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
