using HAICtor.Core.Relay;

namespace HAICtor.Core.Storage;

/// <summary>
/// Emplacements des fichiers de HAICtor. Par défaut %APPDATA%\HAICtor (réglages) et %LOCALAPPDATA%\HAICtor (fichiers
/// propres au poste) ; les dossiers sont injectables pour que les tests
/// n'écrivent jamais dans les vrais fichiers de l'utilisateur.
/// </summary>
public sealed class AppPaths
{
    /// <param name="localDataDirectory">Dossier local, par défaut %LOCALAPPDATA%\HAICtor, ou le dossier de données s'il est imposé.</param>
    /// <param name="userProfile">Profil Windows du poste, par défaut %USERPROFILE% (<see cref="ProfilePaths"/>).</param>
    public AppPaths(string? dataDirectory = null, string? localDataDirectory = null, string? userProfile = null)
    {
        UserProfile = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        DataDirectory = dataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), RelayFiles.DataFolderName);
        LocalDataDirectory = localDataDirectory ?? dataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RelayFiles.DataFolderName);
    }

    public string DataDirectory { get; }

    /// <summary>Profil Windows du poste, remis à la place de %USERPROFILE% dans les dossiers des projets reçus.</summary>
    public string UserProfile { get; }

    /// <summary>Fichiers propres au poste, non itinérants (relais des sessions, réglages passés à Claude Code).</summary>
    public string LocalDataDirectory { get; }

    /// <summary>Dossier racine du relais : un sous-dossier par session lancée par HAICtor.</summary>
    public string RelayDirectory => RelayFiles.DefaultRoot(LocalDataDirectory);

    /// <summary>Réglages passés à Claude Code par l'option --settings (barre d'état et hooks de HAICtor).</summary>
    public string ClaudeSettingsFile => Path.Combine(LocalDataDirectory, "claude-settings.json");

    /// <summary>Synchronisation des réglages : clone de travail du dépôt, état, sauvegardes horodatées.</summary>
    public string SyncDirectory => Path.Combine(LocalDataDirectory, "sync");

    /// <summary>Source commune des agents : activation, propositions de découpage, fichiers d'origine et copies.</summary>
    public string CommonSourceDirectory => Path.Combine(LocalDataDirectory, "common-source");

    /// <summary>Copies des fils des sessions Codex, une par fil, pour les afficher sans relancer Codex.</summary>
    public string CodexThreadsDirectory => Path.Combine(LocalDataDirectory, "codex-threads");

    /// <summary>Copies des fils des sessions Mistral Vibe, une par session Vibe, pour les afficher sans relancer Vibe.</summary>
    public string VibeThreadsDirectory => Path.Combine(LocalDataDirectory, "vibe-threads");

    /// <summary>Images collées dans la saisie du chat, jointes aux messages (<see cref="Chat.PastedImageFolder"/>).</summary>
    public string PastedImagesDirectory => Path.Combine(LocalDataDirectory, "attachments");

    /// <summary>Dossier partagé par les sessions libres d'un groupe (mémoire et CLAUDE.md du groupe).</summary>
    public string GroupSessionsDirectory(Guid groupId) => Path.Combine(LocalDataDirectory, "Groupes", groupId.ToString());

    /// <summary>Journal et suivis du superviseur vocal, propres au poste.</summary>
    public string SupervisorFile => Path.Combine(LocalDataDirectory, "supervisor.json");

    /// <summary>Base des statistiques d'utilisation (tokens par réponse, relevés des jauges), propre au poste.</summary>
    public string StatsDatabaseFile => Path.Combine(LocalDataDirectory, "stats.db");

    /// <summary>Derniers tarifs des modèles lus en ligne (<see cref="Stats.ModelPriceUpdater"/>).</summary>
    public string ModelPricesFile => Path.Combine(LocalDataDirectory, "model-prices.json");

    /// <summary>Demandes de session d'autres logiciels et réponses de HAICtor, signe de vie compris.</summary>
    public string SessionRequestsDirectory => Path.Combine(LocalDataDirectory, "Echanges", "Sessions");

    /// <summary>Dossiers où ouvrir une session, passés par un second lancement de HAICtor (menu contextuel de l'Explorateur).</summary>
    public string FolderRequestsDirectory => Path.Combine(LocalDataDirectory, "Echanges", "Dossiers");

    /// <summary>Annonce vocale et mot clé : Piper, ses voix, Vosk et son modèle, téléchargés à l'activation.</summary>
    public string SpeechDirectory => Path.Combine(LocalDataDirectory, "voix");

    /// <summary>Journal horodaté de l'application (<see cref="Diagnostics.Log"/>), un fichier par jour.</summary>
    public string LogsDirectory => Path.Combine(LocalDataDirectory, "logs");

    public string SettingsFile =>Path.Combine(DataDirectory, "settings.json");

    public string WorkspaceFile => Path.Combine(DataDirectory, "workspace.json");

    public string SessionsFile => Path.Combine(DataDirectory, "sessions.json");

    /// <summary>Rappels programmés, propres au poste : hors de la synchronisation des réglages.</summary>
    public string RemindersFile => Path.Combine(DataDirectory, "reminders.json");
}
