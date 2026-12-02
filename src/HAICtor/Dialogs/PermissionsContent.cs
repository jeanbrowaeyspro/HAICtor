using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Localization;

namespace HAICtor.Dialogs;

/// <summary>
/// Contenu de l'éditeur des permissions de Claude Code : un onglet par fichier de réglages (utilisateur, projet, local),
/// avec ses règles autorisées, demandées, refusées et ses dossiers supplémentaires, une par ligne.
/// </summary>
public static class PermissionsContent
{
    /// <summary>Champs d'un onglet : propriété du fichier et libellé (clé de traduction).</summary>
    private static readonly (string Property, string Label)[] Lists =
    [
        (nameof(PermissionFileEditor.Allow), "Allowed rules"),
        (nameof(PermissionFileEditor.Ask), "Rules asked each time"),
        (nameof(PermissionFileEditor.Deny), "Denied rules"),
        (nameof(PermissionFileEditor.Directories), "Additional folders"),
    ];

    public static TabControl Create(PermissionsEditor editor)
    {
        var tabs = new TabControl();
        foreach (var file in editor.Files)
            tabs.Items.Add(new TabItem { Header = file.Title, Content = Page(file) });
        tabs.SelectedIndex = editor.SelectedIndex;
        return tabs;
    }

    private static FrameworkElement Page(PermissionFileEditor file)
    {
        var text = Localizer.Instance;
        var page = new DockPanel { DataContext = file, Width = 760, Height = 470, Margin = new Thickness(0, 10, 0, 0) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBox
        {
            Text = file.Path,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = null,
            FontFamily = Theming.UiFonts.Monospace,
        });
        var hint = new TextBlock { Text = text["One rule per line, for example Bash(npm run test:*), Read(./docs/**) or WebFetch(domain:example.com)."] };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "MutedWrapText");
        header.Children.Add(hint);
        DockPanel.SetDock(header, Dock.Top);
        page.Children.Add(header);

        var grid = new UniformGrid { Rows = 2, Columns = 2 };
        foreach (var (property, label) in Lists)
        {
            var field = new DockPanel { Margin = new Thickness(0, 0, 10, 10) };
            var title = HaictorDialog.FieldLabel(text[label]);
            DockPanel.SetDock(title, Dock.Top);
            field.Children.Add(title);
            var box = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Top,
                FontFamily = Theming.UiFonts.Monospace,
            };
            box.SetBinding(TextBox.TextProperty, new Binding(property) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            field.Children.Add(box);
            grid.Children.Add(field);
        }
        page.Children.Add(grid);
        return page;
    }
}
