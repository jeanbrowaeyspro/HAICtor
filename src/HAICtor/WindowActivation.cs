using System.Windows;

namespace HAICtor;

/// <summary>Retour d'une fenêtre déjà ouverte devant les autres.</summary>
internal static class WindowActivation
{
    /// <summary>Fenêtre restaurée si elle est réduite (agrandie si elle l'était avant), puis activée.</summary>
    public static void BringToFront(this Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            SystemCommands.RestoreWindow(window);
        window.Activate();
    }
}
