using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Dialogs;

namespace HAICtor.Sessions;

/// <summary>Choix devant une mise à jour prête alors que des sessions travaillent.</summary>
public enum UpdateWhileWorking
{
    RestartNow,
    WaitForTasks,
    Cancel,
}

/// <summary>
/// Confirmations avant de couper net des sessions qui travaillent : mise à jour prête à installer, fermeture de HAICtor.
/// </summary>
internal static class WorkingSessionsDialog
{
    /// <summary>Mise à jour téléchargée : redémarrer maintenant, attendre la fin des tâches, ou annuler.</summary>
    public static UpdateWhileWorking AskBeforeUpdate(string version, IReadOnlyList<Session> working)
    {
        var text = Localizer.Instance.Format("Version {0} of HAICtor is ready to be installed.", version)
            + Environment.NewLine + Environment.NewLine + Describe(working)
            + Environment.NewLine + Environment.NewLine + Localizer.Instance["Restarting now will cut them off abruptly."];
        DialogButton[] buttons =
        [
            new("Restart now"),
            new("Wait for tasks to finish", IsDefault: true),
            DialogButton.Cancel,
        ];
        return Show("Update available", text, buttons) switch
        {
            0 => UpdateWhileWorking.RestartNow,
            1 => UpdateWhileWorking.WaitForTasks,
            _ => UpdateWhileWorking.Cancel,
        };
    }

    /// <summary>Fermeture de HAICtor par l'utilisateur : vrai pour fermer tout de suite.</summary>
    public static bool ConfirmClose(IReadOnlyList<Session> working)
    {
        var text = Describe(working)
            + Environment.NewLine + Environment.NewLine + Localizer.Instance["Closing HAICtor now will cut them off abruptly."];
        DialogButton[] buttons = [new("Close now"), new("Cancel", IsDefault: true, IsCancel: true)];
        return Show("Close HAICtor", text, buttons) == 0;
    }

    /// <summary>Redémarrage par le menu Fichier pendant que des sessions travaillent : vrai pour redémarrer quand même.</summary>
    public static bool ConfirmRestart(IReadOnlyList<Session> working)
    {
        var text = Describe(working)
            + Environment.NewLine + Environment.NewLine + Localizer.Instance["Restarting now will cut them off abruptly."];
        DialogButton[] buttons = [new("Restart now"), new("Cancel", IsDefault: true, IsCancel: true)];
        return Show("Restart HAICtor", text, buttons) == 0;
    }

    /// <summary>Nombre de sessions au travail et leurs noms, un par ligne.</summary>
    internal static string Describe(IReadOnlyList<Session> working) =>
        (working.Count == 1
            ? Localizer.Instance["1 session is working:"]
            : Localizer.Instance.Format("{0} sessions are working:", working.Count))
        + string.Concat(working.Select(s => Environment.NewLine + "  - " + s.Name));

    private static int Show(string titleKey, string text, IReadOnlyList<DialogButton> buttons) =>
        new HaictorDialog(Localizer.Instance[titleKey], HaictorDialog.MessageText(text), buttons).ShowModal();
}
