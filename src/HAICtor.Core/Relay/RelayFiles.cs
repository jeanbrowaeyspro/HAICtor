namespace HAICtor.Core.Relay;

/// <summary>
/// Fichiers d'état écrits par HAICtor.Relay (appelé par Claude Code pour la barre d'état et les hooks) et lus par HAICtor :
/// un dossier par session HAICtor, sous %LOCALAPPDATA%\HAIC\relay. Fichier partagé par les deux projets.
/// </summary>
public static class RelayFiles
{
    /// <summary>Variable d'environnement de la session : identifiant HAICtor de la session (Guid, format N).</summary>
    public const string SessionVariable = "HAICTOR_SESSION";

    /// <summary>Variable d'environnement de la session : dossier racine des fichiers d'état.</summary>
    public const string RootVariable = "HAICTOR_RELAY_DIR";

    /// <summary>Entrée JSON complète de la dernière barre d'état.</summary>
    public const string StatusFileName = "status.json";

    /// <summary>Une ligne JSON par hook reçu (<see cref="RelayEvent"/>).</summary>
    public const string EventsFileName = "events.jsonl";

    /// <summary>Nom de l'exécutable du relais, livré à côté de HAICtor.exe.</summary>
    public const string ExecutableName = "HAICtor.Relay.exe";

    /// <summary>Arguments du relais : barre d'état ou hook.</summary>
    public const string StatusCommand = "status";
    public const string HookCommand = "hook";

    /// <summary>
    /// Nom des dossiers de données sous %APPDATA% et %LOCALAPPDATA%, celui d'avant le renommage en HAICtor, gardé tel
    /// quel : chemin des demandes de session connu des autres logiciels (TwinCATPlus), dossiers des sessions libres
    /// des groupes (historique de Claude Code rattaché à ce chemin), réglages repris sans migration.
    /// </summary>
    public const string DataFolderName = "HAIC";

    private const string FolderName = "relay";

    /// <summary>Dossier racine par défaut, sous le dossier local (non itinérant) de l'utilisateur.</summary>
    public static string DefaultRoot(string? localDataDirectory = null) =>
        Path.Combine(localDataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName), FolderName);

    /// <summary>Clé de dossier d'une session : son identifiant HAICtor.</summary>
    public static string Key(Guid sessionId) => sessionId.ToString("N");

    /// <summary>Dossier d'une session, ou null si la clé n'est pas un identifiant valide (jamais de chemin arbitraire).</summary>
    public static string? SessionFolder(string root, string? key) =>
        Guid.TryParseExact(key, "N", out var id) ? Path.Combine(root, Key(id)) : null;
}
