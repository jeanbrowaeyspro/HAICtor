using System.Runtime.InteropServices;
using HAICtor.Core.Diagnostics;
using Microsoft.Win32;

namespace HAICtor.Audio;

/// <summary>État du poste qui interdit de parler : micro pris par une autre application, mode "Ne pas déranger".</summary>
internal static class SystemAttention
{
    private const string MicrophoneKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// <summary>
    /// Une autre application que HAICtor se sert du micro : Windows note pour chaque application le début et la fin de sa
    /// dernière utilisation, une fin à zéro veut dire en cours.
    /// </summary>
    public static bool MicrophoneBusy()
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(MicrophoneKey);
            if (root is null)
                return false;
            List<(string Name, long Stop)> apps = [];
            Read(root, apps);
            using (var nonPackaged = root.OpenSubKey("NonPackaged"))
                if (nonPackaged is not null)
                    Read(nonPackaged, apps);
            return MicrophoneBusy(apps, Environment.ProcessPath ?? "");
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Error("Lecture de l'utilisation du micro en échec", exception);
            return false;
        }
    }

    /// <summary>
    /// Micro en cours d'utilisation par une application de la liste autre que <paramref name="ownPath"/> (clé de Windows :
    /// chemin de l'exe dont les \ sont remplacés par des #).
    /// </summary>
    internal static bool MicrophoneBusy(IEnumerable<(string Name, long Stop)> apps, string ownPath)
    {
        var own = ownPath.Replace('\\', '#');
        return apps.Any(app => app.Stop == 0 && !string.Equals(app.Name, own, StringComparison.OrdinalIgnoreCase));
    }

    private static void Read(RegistryKey parent, List<(string Name, long Stop)> apps)
    {
        foreach (var name in parent.GetSubKeyNames())
        {
            using var app = parent.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is long and > 0 && app.GetValue("LastUsedTimeStop") is long stop)
                apps.Add((name, stop));
        }
    }

    /// <summary>Windows ne veut pas être dérangé : "Ne pas déranger", plein écran, présentation.</summary>
    public static bool DoNotDisturb() =>
        SHQueryUserNotificationState(out var state) == 0 && IsQuiet(state);

    /// <summary>Occupé, jeu ou vidéo en plein écran, mode présentation, heures calmes.</summary>
    internal static bool IsQuiet(int state) => state is 2 or 3 or 4 or 6;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
