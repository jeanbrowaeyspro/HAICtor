namespace HAICtor;

/// <summary>
/// Redémarrage demandé par le menu Fichier : HAICtor se ferme comme pour Quitter (sessions au travail confirmées,
/// questions et saisie gardées comme pour une mise à jour), puis se relance après avoir libéré l'instance unique.
/// </summary>
internal static class AppRestart
{
    /// <summary>Fermeture en cours pour un redémarrage.</summary>
    public static bool Requested { get; set; }

    /// <summary>Relance HAICtor si un redémarrage est demandé, une fois l'instance unique libérée.</summary>
    public static void LaunchIfRequested()
    {
        if (!Requested || Environment.ProcessPath is not { } exe)
            return;
        Requested = false;
        ShellLauncher.TryStart(exe);
    }
}
