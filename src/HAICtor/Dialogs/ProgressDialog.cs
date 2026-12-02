using System.Windows.Controls;
using System.Windows;

namespace HAICtor.Dialogs;

/// <summary>
/// Fenêtre d'attente sans bouton (message et barre continue) pendant une tâche, affichée seulement si la tâche dure
/// plus de 300 ms, pour ne pas clignoter. Elle ne se ferme qu'à la fin de la tâche.
/// </summary>
public static class ProgressDialog
{
    private static readonly TimeSpan Threshold = TimeSpan.FromMilliseconds(300);

    public static async Task<T> RunAsync<T>(string title, string message, Func<Task<T>> work)
    {
        var task = work();
        if (await Task.WhenAny(task, Task.Delay(Threshold)) == task)
            return await task;
        var content = new StackPanel { Width = 420 };
        content.Children.Add(HaictorDialog.MessageText(message));
        content.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 16, 0, 0) });
        var dialog = new HaictorDialog(title, content, []);
        dialog.Closing += (_, e) => e.Cancel = !task.IsCompleted;
        _ = task.ContinueWith(_ => dialog.Close(), TaskScheduler.FromCurrentSynchronizationContext());
        dialog.ShowModal();
        return await task;
    }

    public static Task RunAsync(string title, string message, Func<Task> work) =>
        RunAsync(title, message, async () =>
        {
            await work();
            return true;
        });
}
