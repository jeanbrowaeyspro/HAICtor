using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.ViewModels;
using Microsoft.Win32;

namespace HAICtor.Dialogs;

/// <summary>Dialogues des modèles de vue, construits sur <see cref="HaictorDialog"/> pour suivre le thème.</summary>
public sealed class WpfDialogs : IDialogs
{
    private static readonly DialogButton[] OkCancel = [DialogButton.Ok with { IsCancel = false }, DialogButton.Cancel];

    public bool Confirm(string title, string message) =>
        new HaictorDialog(title, HaictorDialog.MessageText(message), OkCancel).ShowModal() == 0;

    // Non par défaut et à Échap : une réponse distraite ne déclenche jamais l'action.
    private static readonly DialogButton[] YesNo = [new("Yes"), new("No", IsDefault: true, IsCancel: true)];

    public bool AskYesNo(string title, string message) =>
        new HaictorDialog(title, HaictorDialog.MessageText(message), YesNo).ShowModal() == 0;

    public void ShowError(string title, string message) =>
        new HaictorDialog(title, HaictorDialog.MessageText(message), [DialogButton.Ok]).ShowModal();

    public int? Choose(string title, string message, IReadOnlyList<string> choices)
    {
        var buttons = choices.Select((key, i) => new DialogButton(key, IsDefault: i == 0)).Append(DialogButton.Cancel).ToList();
        var result = new HaictorDialog(title, HaictorDialog.MessageText(message), buttons).ShowModal();
        return result >= 0 && result < choices.Count ? result : null;
    }

    public string? AskText(string title, string label, string initialValue) =>
        AskName(title, label, initialValue, null)?.Name;

    public (string Name, int Place)? AskNameAndPlace(string title, string label, string placeLabel, IReadOnlyList<string> places, int selected) =>
        AskName(title, label, "", (placeLabel, places, selected));

    public int? ChoosePlace(string title, string label, IReadOnlyList<string> places, int selected)
    {
        var list = new ComboBox { ItemsSource = places, SelectedIndex = selected, MinWidth = 360 };
        var panel = new StackPanel();
        panel.Children.Add(HaictorDialog.FieldLabel(label));
        panel.Children.Add(list);
        var dialog = new HaictorDialog(title, panel, OkCancel);
        dialog.Loaded += (_, _) => list.Focus();
        return dialog.ShowModal() == 0 && list.SelectedIndex >= 0 ? list.SelectedIndex : null;
    }

    /// <summary>Saisie d'un nom, suivie si demandé d'une liste d'emplacements.</summary>
    private static (string Name, int Place)? AskName(
        string title, string label, string initialValue, (string Label, IReadOnlyList<string> Places, int Selected)? place)
    {
        var box = new TextBox { Text = initialValue, MinWidth = 360 };
        var panel = new StackPanel();
        panel.Children.Add(HaictorDialog.FieldLabel(label));
        panel.Children.Add(box);
        var places = new ComboBox();
        if (place is { } choice)
        {
            var placeLabel = HaictorDialog.FieldLabel(choice.Label);
            placeLabel.Margin = new Thickness(0, 16, 0, 6);
            panel.Children.Add(placeLabel);
            places.ItemsSource = choice.Places;
            places.SelectedIndex = choice.Selected;
            panel.Children.Add(places);
        }
        var dialog = new HaictorDialog(title, panel, OkCancel);
        dialog.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return dialog.ShowModal() == 0 && box.Text.Trim() is { Length: > 0 } text ? (text, places.SelectedIndex) : null;
    }

    public (string Name, string Variables)? EditEnvironment(string title, string name, string variables)
    {
        var nameBox = new TextBox { Text = name, MinWidth = 420 };
        var variablesBox = new TextBox
        {
            Text = variables,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 180,
            FontFamily = Theming.UiFonts.Monospace,
        };
        var panel = new StackPanel();
        panel.Children.Add(HaictorDialog.FieldLabel(Core.Localization.Localizer.Instance["Name"]));
        panel.Children.Add(nameBox);
        var variablesLabel = HaictorDialog.FieldLabel(Core.Localization.Localizer.Instance["Environment variables (one NAME=value per line)"]);
        variablesLabel.Margin = new Thickness(0, 16, 0, 6);
        panel.Children.Add(variablesLabel);
        panel.Children.Add(variablesBox);
        var dialog = new HaictorDialog(title, panel, OkCancel);
        dialog.Loaded += (_, _) => nameBox.Focus();
        if (dialog.ShowModal() != 0 || nameBox.Text.Trim() is not { Length: > 0 } newName)
            return null;
        return (newName, variablesBox.Text);
    }

    public bool EditPermissions(string title, Core.ClaudeCode.PermissionsEditor editor)
    {
        var tabs = PermissionsContent.Create(editor);
        var dialog = new HaictorDialog(title, tabs, OkCancel);
        dialog.KeepSizeAcrossTabs(tabs, null, _ => { });
        return dialog.ShowModal() == 0;
    }

    public string? ChooseFolder(string title, string? initialFolder)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (initialFolder is not null && Directory.Exists(initialFolder))
            dialog.InitialDirectory = initialFolder;
        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FolderName : null;
    }
}
