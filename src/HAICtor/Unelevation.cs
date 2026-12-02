using System.ComponentModel;
using System.Diagnostics;
using HAICtor.Core.Diagnostics;

namespace HAICtor;

/// <summary>
/// HAICtor lancé en administrateur alors que le bureau Windows ne l'est pas (installeur ou console élevés, mise à jour
/// lancée par un HAICtor déjà élevé) : Windows bloque alors l'outil Capture (Impr. écran, Win+Maj+S) quand HAICtor a le
/// focus, et Claude Code, ses outils et la mise à jour suivante héritent de l'élévation. HAICtor se relance par
/// l'Explorateur, au niveau de l'utilisateur.
/// </summary>
internal static class Unelevation
{
    /// <summary>Vrai si une copie non élevée de HAICtor est lancée : l'instance en cours doit alors se fermer.</summary>
    public static bool RelaunchIfElevated()
    {
        if (!Environment.IsPrivilegedProcess || NativeMethods.IsShellElevated() != false || Environment.ProcessPath is not { } exe)
            return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false });
            Log.Info("Lancé en administrateur : relance au niveau de l'utilisateur par l'Explorateur");
            return process is not null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            Log.Error("Relance non élevée impossible, HAICtor reste en administrateur", exception);
            return false;
        }
    }
}
