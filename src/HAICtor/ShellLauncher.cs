using System.ComponentModel;
using System.Diagnostics;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Dialogs;

namespace HAICtor;

/// <summary>
/// Ouverture par Windows d'un fichier, d'un dossier ou d'une adresse (programme associé, navigateur, explorateur).
/// Un échec (aucune association, fichier absent, élévation refusée) est journalisé, jamais levé.
/// </summary>
internal static class ShellLauncher
{
    /// <summary>Ouvre la cible ; échec : journalisé et signalé à l'utilisateur.</summary>
    public static void Open(string target)
    {
        if (TryStart(target) is { } failure)
            new WpfDialogs().ShowError(Localizer.Instance["Open"], failure.Message);
    }

    /// <summary>Lance la cible sans rien afficher ; échec : journalisé et rendu.</summary>
    public static Exception? TryStart(string target, string arguments = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            Log.Error($"Ouverture impossible : {target}", exception);
            return exception;
        }
    }
}
