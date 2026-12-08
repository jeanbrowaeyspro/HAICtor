using HAICtor.Core.Relay;
using HAICtor.Core.Requests;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.Storage;

/// <summary>
/// Reprise au démarrage des données d'avant le renommage en HAICtor : dossiers %APPDATA%\HAIC et %LOCALAPPDATA%\HAIC
/// déplacés vers ceux de HAICtor, fichiers du journal renommés, historique de Claude Code des sessions libres des
/// groupes rattaché à leur nouveau dossier. Sans ancien dossier (poste neuf, reprise déjà faite), rien ne change.
/// Un fichier verrouillé reste à l'ancien emplacement et sera repris au démarrage suivant ; un fichier déjà présent
/// au nouvel emplacement l'emporte sur l'ancien.
/// </summary>
public static class LegacyDataMigration
{
    private const string LegacyLogPrefix = "haic-";
    private const string LogPrefix = "haictor-";
    private const string GroupsFolder = "Groupes";

    /// <summary>Reprise vers les dossiers par défaut ; rend vrai si quelque chose a été repris.</summary>
    public static bool Run(AppPaths paths) => Run(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), RelayFiles.LegacyDataFolderName),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RelayFiles.LegacyDataFolderName),
        paths,
        new[] { TranscriptLocator.ConfigDirectory(), TranscriptLocator.DefaultConfigDirectory }
            .Select(directory => Path.Combine(directory, "projects"))
            .Distinct(StringComparer.OrdinalIgnoreCase));

    /// <param name="legacyDataDirectory">Ancien dossier des réglages (%APPDATA%\HAIC).</param>
    /// <param name="legacyLocalDirectory">Ancien dossier local (%LOCALAPPDATA%\HAIC).</param>
    /// <param name="projectsRoots">Dossiers projects de Claude Code où rattacher l'historique des sessions libres.</param>
    public static bool Run(string legacyDataDirectory, string legacyLocalDirectory, AppPaths paths, IEnumerable<string> projectsRoots)
    {
        var moved = MoveTree(legacyDataDirectory, paths.DataDirectory);
        moved |= MoveTree(legacyLocalDirectory, paths.LocalDataDirectory);
        moved |= RenameLogs(paths.LogsDirectory);
        Attempt(() => File.Delete(Path.Combine(paths.SessionRequestsDirectory, SessionRequestChannel.LegacyHeartbeatName)));
        var legacyGroups = TranscriptLocator.EncodeFolder(Path.Combine(legacyLocalDirectory, GroupsFolder)) + "-";
        var groups = TranscriptLocator.EncodeFolder(Path.Combine(paths.LocalDataDirectory, GroupsFolder)) + "-";
        foreach (var root in projectsRoots.Where(Directory.Exists))
        {
            foreach (var directory in Directory.EnumerateDirectories(root, legacyGroups + "*").ToList())
                moved |= MoveTree(directory, Path.Combine(root, groups + Path.GetFileName(directory)[legacyGroups.Length..]));
        }
        return moved;
    }

    /// <summary>Déplace un dossier d'un coup, sinon fichier par fichier ; rend vrai si quelque chose a bougé.</summary>
    private static bool MoveTree(string source, string target)
    {
        if (!Directory.Exists(source))
            return false;
        if (!Directory.Exists(target)
            && Attempt(() => Directory.CreateDirectory(Path.GetDirectoryName(target)!))
            && Attempt(() => Directory.Move(source, target)))
            return true;
        var moved = false;
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source).ToList())
        {
            var destination = Path.Combine(target, Path.GetFileName(file));
            moved |= File.Exists(destination) ? Attempt(() => File.Delete(file)) : Attempt(() => File.Move(file, destination));
        }
        foreach (var directory in Directory.EnumerateDirectories(source).ToList())
            moved |= MoveTree(directory, Path.Combine(target, Path.GetFileName(directory)));
        Attempt(() => Directory.Delete(source));
        return moved;
    }

    /// <summary>Fichiers du journal à l'ancien préfixe renommés ; celui d'un jour déjà écrit sous le nouveau nom est supprimé.</summary>
    private static bool RenameLogs(string directory)
    {
        if (!Directory.Exists(directory))
            return false;
        var renamed = false;
        foreach (var file in Directory.EnumerateFiles(directory, LegacyLogPrefix + "*.log").ToList())
        {
            var destination = Path.Combine(directory, LogPrefix + Path.GetFileName(file)[LegacyLogPrefix.Length..]);
            renamed |= File.Exists(destination) ? Attempt(() => File.Delete(file)) : Attempt(() => File.Move(file, destination));
        }
        return renamed;
    }

    private static bool Attempt(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
