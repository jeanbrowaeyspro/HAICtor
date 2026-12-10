using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using HAICtor.Core.Chat.QuickActions;
using HAICtor.Core.Localization;
using HAICtor.Dialogs;
using HAICtor.Theming;

namespace HAICtor.Chat;

/// <summary>
/// Formulaire d'une commande personnalisée (nom, description, instructions, emplacement expliqué par une phrase), sur
/// <see cref="HaictorDialog"/>. Un refus d'enregistrement (nom déjà pris, envoi au dépôt refusé) est signalé et le
/// formulaire revient tel quel.
/// </summary>
public static class CustomCommandDialog
{
    /// <summary>Vrai si la commande a été enregistrée.</summary>
    public static async Task<bool> ShowAsync(CustomCommandForm form, CustomCommandManager manager)
    {
        var tr = Localizer.Instance;
        var title = tr[form.IsNew ? "New command" : "Edit command"];
        await ProgressDialog.RunAsync(title, tr["Reading the plugins you can write to..."], () => manager.LoadTargetsAsync());
        form.Use(manager);
        while (true)
        {
            var dialog = new HaictorDialog(title, Content(form),
                [new DialogButton("Save", IsDefault: true, EnabledWhen: nameof(CustomCommandForm.IsValid)), DialogButton.Cancel]);
            if (dialog.ShowModal() != 0)
                return false;
            var result = await ProgressDialog.RunAsync(title, CommandActions.WaitMessage(form.Location), () => form.SaveAsync(manager));
            if (CommandActions.Report(title, result))
                return true;
        }
    }

    private static FrameworkElement Content(CustomCommandForm form)
    {
        var tr = Localizer.Instance;
        var panel = new StackPanel { DataContext = form, Width = 560 };

        Add(panel, tr["Name (lowercase letters, digits and dashes): it is typed as /name"], first: true);
        var name = Field(nameof(CustomCommandForm.Name));
        name.FontFamily = UiFonts.Monospace;
        panel.Children.Add(name);

        Add(panel, tr["Description (shown in the menu)"]);
        panel.Children.Add(Field(nameof(CustomCommandForm.Description)));

        Add(panel, tr["Instructions sent to the agent"]);
        var instructions = Field(nameof(CustomCommandForm.Instructions));
        instructions.AcceptsReturn = true;
        instructions.TextWrapping = TextWrapping.Wrap;
        instructions.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        instructions.Height = 220;
        panel.Children.Add(instructions);

        Add(panel, tr["Location"]);
        var places = new ComboBox { IsEnabled = form.Locations.Count > 1 };
        places.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(CustomCommandForm.Locations)));
        places.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(CustomCommandForm.Location)));
        panel.Children.Add(places);
        var help = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        help.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
        help.SetBinding(TextBlock.TextProperty, new Binding(nameof(CustomCommandForm.Help)));
        panel.Children.Add(help);

        panel.Loaded += (_, _) =>
        {
            var target = form.Name.Length == 0 ? name : instructions;
            target.Focus();
        };
        return panel;
    }

    private static TextBox Field(string path)
    {
        var box = new TextBox();
        box.SetBinding(TextBox.TextProperty, new Binding(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        return box;
    }

    private static void Add(Panel panel, string label, bool first = false)
    {
        var text = HaictorDialog.FieldLabel(label);
        if (!first)
            text.Margin = new Thickness(0, 14, 0, 6);
        panel.Children.Add(text);
    }
}
