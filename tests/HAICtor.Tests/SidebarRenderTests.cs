using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HAICtor.Core.Localization;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Core.ViewModels;
using HAICtor.Sidebar;
using HAICtor.Theming;

namespace HAICtor.Tests;

/// <summary>
/// Rendu hors écran de la barre latérale en français, thèmes sombre et clair : session libre sous son groupe avec son
/// icône, bouton "+" de la ligne sélectionnée, bouton Nouvelle session de la barre d'outils.
/// </summary>
public sealed class SidebarRenderTests
{
    [Theory]
    [InlineData(ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Light)]
    public void FreeSession_AndPlusButton_RenderInFrench(ThemeChoice choice)
    {
        using var temp = new TempDirectory();
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? temp.Path;
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(choice);
            try
            {
                var store = new WorkspaceStore(new AppPaths(temp.Path));
                var group = store.AddGroup(null, "Clients");
                var project = store.AddProject(group, "Scierie", @"C:\Travail\Scierie");
                var free = store.AddSession(group.FreeSessions, group.FreeSessions.Environments[0], "Question libre");
                store.AddSession(project, project.Environments[0], "Réglage axes");
                var settings = new AppSettings();
                settings.ExpandedNodes.UnionWith([group.Id, project.Id]);
                using var sidebar = new SidebarViewModel(store, settings, new ScriptedDialogs());
                sidebar.Select(project.Id);
                var view = new SidebarView { DataContext = sidebar };

                var image = UiThread.Render(view, 360, 400, Path.Combine(captures, $"sidebar_free_session_{choice}.png"));

                var dark = UiThread.Luminance(image, 350, 390) < 80;
                Assert.Equal(choice == ThemeChoice.Dark, dark);
                var rows = ChatViewRenderTests.Descendants<TreeViewItem>(view)
                    .ToDictionary(item => ((TreeNode)item.DataContext).Name, Header);
                Assert.Equal(["Clients", "Question libre", "Scierie", "Réglage axes"], rows.Keys);
                Assert.Equal("\uE8F2", Icon(rows["Question libre"]));
                Assert.Equal("\uE8BD", Icon(rows["Réglage axes"]));
                // Bouton de session toujours visible sur les groupes et projets, bouton de projet sur les groupes.
                Assert.Equal(
                    [Visibility.Visible, Visibility.Collapsed, Visibility.Visible, Visibility.Collapsed],
                    rows.Values.Select(row => PlusButton(row).Visibility));
                Assert.Equal(
                    [Visibility.Visible, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed],
                    rows.Values.Select(row => RowButton(row, "NewProjectButton").Visibility));
                Assert.Equal(
                    [Visibility.Visible, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed],
                    rows.Values.Select(row => RowButton(row, "NewSubGroupButton").Visibility));
                Assert.Equal("Nouveau dossier", RowButton(rows["Clients"], "NewSubGroupButton").ToolTip);
                Assert.Equal("Nouvelle session", PlusButton(rows["Scierie"]).ToolTip);
                Assert.Equal("Nouveau projet", RowButton(rows["Clients"], "NewProjectButton").ToolTip);
                // Boutons plus hauts que l'en-tête mais contenus dans la ligne surlignée (marge de 4 px autour de l'en-tête).
                foreach (var name in new[] { "NewSessionButton", "NewSubGroupButton", "NewProjectButton" })
                {
                    var button = RowButton(rows["Clients"], name);
                    var top = button.TranslatePoint(new Point(0, 0), rows["Clients"]).Y;
                    Assert.InRange(top, -4, -1);
                    Assert.InRange(top + button.ActualHeight, rows["Clients"].ActualHeight + 1, rows["Clients"].ActualHeight + 4);
                }
                // Double-clic sur le "+" : le second appui n'atteint pas le bouton, une seule session lancée.
                Assert.False(PressHandled(PlusButton(rows["Scierie"]), 1));
                Assert.True(PressHandled(PlusButton(rows["Scierie"]), 2));
                Assert.Equal("Nouvelle session libre", ((Button)view.FindName("NewSessionToolbarButton")).ToolTip);
                Assert.Same(free, ((SessionNode)sidebar.AllNodes().First(n => n.Name == "Question libre")).Session);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    [Fact]
    public void DragNearTreeEdge_ScrollsAndStopsOutsideEdgeZones()
    {
        using var temp = new TempDirectory();
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            try
            {
                var store = new WorkspaceStore(new AppPaths(temp.Path));
                for (var index = 0; index < 40; index++)
                    store.AddGroup(null, $"Groupe {index}");
                using var sidebar = new SidebarViewModel(store, new AppSettings(), new ScriptedDialogs());
                var view = new SidebarView { DataContext = sidebar };
                UiThread.Render(view, 360, 240);

                var tree = (TreeView)view.FindName("Tree");
                var drag = new DragScroller(tree);
                var scroller = Assert.IsType<ScrollViewer>(drag.Scroller);
                Assert.True(scroller.ScrollableHeight > 0);
                try
                {
                    drag.Track(new Point(0, tree.ActualHeight / 2));
                    Assert.False(drag.IsEnabled);
                    Assert.False(drag.ScrollOnce());

                    drag.Track(new Point(0, tree.ActualHeight - 1));
                    Assert.True(drag.IsEnabled);
                    Assert.True(drag.ScrollOnce());
                    Assert.True(scroller.VerticalOffset > 0);
                    var offset = scroller.VerticalOffset;

                    drag.Track(new Point(0, tree.ActualHeight / 2));
                    Assert.False(drag.IsEnabled);
                    Assert.False(drag.ScrollOnce());
                    Assert.Equal(offset, scroller.VerticalOffset);

                    drag.Track(new Point(0, 1));
                    Assert.True(drag.IsEnabled);
                    Assert.True(drag.ScrollOnce());
                    Assert.True(scroller.VerticalOffset < offset);
                }
                finally
                {
                    drag.Stop();
                }
                Assert.False(drag.IsEnabled);
            }
            finally
            {
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }

    /// <summary>En-tête d'une ligne de l'arbre, sans ses lignes enfants.</summary>
    private static FrameworkElement Header(TreeViewItem item) => (FrameworkElement)item.Template.FindName("PART_Header", item);

    private static Button PlusButton(FrameworkElement header) => RowButton(header, "NewSessionButton");

    private static Button RowButton(FrameworkElement header, string name) =>
        ChatViewRenderTests.Descendants<Button>(header).Single(b => b.Name == name);

    /// <summary>Appui gauche simulé sur le bouton (ClickCount n'a qu'un accesseur interne) : vrai s'il est arrêté.</summary>
    private static bool PressHandled(Button button, int clickCount)
    {
        var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
        };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(press, clickCount);
        button.RaiseEvent(press);
        return press.Handled;
    }

    private static string Icon(FrameworkElement header) =>
        ChatViewRenderTests.Descendants<TextBlock>(header).First(t => t.Name == "Icon").Text;
}
