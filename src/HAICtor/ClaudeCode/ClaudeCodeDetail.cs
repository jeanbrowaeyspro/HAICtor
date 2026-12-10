using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Dialogs;

namespace HAICtor.ClaudeCode;

/// <summary>
/// Fenêtre Détail de l'alerte de changement de Claude Code : une ligne par famille de fonctions de HAICtor, son état et
/// ce qui n'a pas été reconnu, avec les boutons Relancer le contrôle et Copier le rapport.
/// </summary>
public static class ClaudeCodeDetail
{
    public static HaictorDialog CreateDialog(ClaudeCodeWatch watch) =>
        new(Localizer.Instance["Claude Code and HAICtor"], CreateContent(watch), [DialogButton.Ok]);

    private static StackPanel CreateContent(ClaudeCodeWatch watch)
    {
        var list = new StackPanel();
        var recheck = new Button { Content = Localizer.Instance["Run the check again"], MinWidth = 140 };
        var copy = new Button { Content = Localizer.Instance["Copy the report"], MinWidth = 140, Margin = new Thickness(8, 0, 0, 0) };
        recheck.Click += async (_, _) =>
        {
            try
            {
                await watch.RunCheckAsync();
            }
            catch (Exception exception)
            {
                Log.Warning("Relance du contrôle de Claude Code en échec", exception);
            }
        };
        copy.Click += (_, _) => CopyReport(watch);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(recheck);
        buttons.Children.Add(copy);

        void Fill()
        {
            list.Children.Clear();
            foreach (var family in watch.Families)
                list.Children.Add(Row(family));
            recheck.IsEnabled = !watch.IsChecking;
        }

        var panel = new StackPanel { MinWidth = 480 };
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        System.ComponentModel.PropertyChangedEventHandler changed = (_, _) => Fill();
        watch.PropertyChanged += changed;
        panel.Unloaded += (_, _) => watch.PropertyChanged -= changed;
        Fill();
        return panel;
    }

    private static UIElement Row(FamilyStatus family)
    {
        var localizer = Localizer.Instance;
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var title = new TextBlock
        {
            Text = $"{localizer[FunctionFamilies.Label(family.Family)]} : {localizer[family.IsDegraded ? "degraded" : "OK"]}",
            FontWeight = family.IsDegraded ? FontWeights.SemiBold : FontWeights.Normal,
        };
        row.Children.Add(title);
        foreach (var reason in family.Reasons)
        {
            var text = new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Margin = new Thickness(16, 0, 0, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "HaictorMutedTextBrush");
            row.Children.Add(text);
        }
        return row;
    }

    private static void CopyReport(ClaudeCodeWatch watch)
    {
        try
        {
            Clipboard.SetText(watch.BuildReport());
        }
        catch (COMException exception)
        {
            Log.Warning("Copie du rapport de Claude Code dans le presse-papier en échec", exception);
        }
    }
}
