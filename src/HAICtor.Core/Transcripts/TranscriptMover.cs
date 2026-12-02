using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Déplace l'historique d'une session (fichier .jsonl et dossier &lt;identifiant&gt; s'il existe) vers le dossier de
/// stockage d'un autre dossier de travail, pour que Claude Code la retrouve à la reprise. Tout ou rien : si le dossier
/// ne peut pas suivre, le fichier revient à sa place.
/// </summary>
public sealed class TranscriptMover
{
    /// <summary>Nombre d'essais quand un fichier est encore ouvert (processus de Claude Code en cours d'arrêt).</summary>
    public int Attempts { get; init; } = 10;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Deux chemins sur le même volume : déplacement direct, sinon copie puis suppression. Réglable par les tests.</summary>
    internal Func<string, string, bool> SameVolume { get; init; } = (source, target) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Déplace l'historique ; rien à faire s'il n'existe pas encore ou s'il est déjà au bon endroit.</summary>
    /// <exception cref="IOException">Destination déjà occupée, ou fichier toujours verrouillé après tous les essais.</exception>
    public void Move(Guid sessionId, string sourceRoot, string sourceFolder, string targetRoot, string targetFolder)
    {
        var sourceFile = TranscriptLocator.Locate(sourceRoot, sourceFolder, sessionId);
        var targetFile = TranscriptLocator.Expected(targetRoot, targetFolder, sessionId);
        if (string.Equals(Path.GetFullPath(sourceFile), Path.GetFullPath(targetFile), StringComparison.OrdinalIgnoreCase))
            return;
        var sourceDirectory = TranscriptLocator.SessionFolder(sourceFile, sessionId);
        var targetDirectory = TranscriptLocator.SessionFolder(targetFile, sessionId);
        var moveFile = File.Exists(sourceFile);
        var moveDirectory = Directory.Exists(sourceDirectory);
        if (!moveFile && !moveDirectory)
            return;
        if (moveFile && File.Exists(targetFile))
            throw Occupied(targetFile);
        if (moveDirectory && Directory.Exists(targetDirectory))
            throw Occupied(targetDirectory);

        Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
        if (moveFile)
            Retry(() => File.Move(sourceFile, targetFile));
        if (!moveDirectory)
            return;
        try
        {
            MoveDirectory(sourceDirectory, targetDirectory);
        }
        catch (Exception exception) when (moveFile)
        {
            try
            {
                Retry(() => File.Move(targetFile, sourceFile));
            }
            catch (IOException rollback)
            {
                Log.Error($"Historique {sessionId} : fichier .jsonl resté dans {targetFile}, dossier de session non déplacé", rollback);
            }
            Log.Warning($"Historique {sessionId} : dossier de session non déplacé", exception);
            throw;
        }
    }

    private static IOException Occupied(string path) =>
        new(Localizer.Instance.Format("A history already exists at the destination: {0}", path));

    private void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException) when (attempt < Attempts)
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }

    /// <summary>
    /// Déplacement d'un dossier, aussi d'un disque à l'autre : copie (effacée si elle échoue, pour que l'essai suivant
    /// reparte d'une destination libre) puis suppression de l'original. Copie complète mais original verrouillé :
    /// l'historique est à sa nouvelle place, l'original reste et est signalé dans le journal.
    /// </summary>
    private void MoveDirectory(string source, string target)
    {
        if (SameVolume(source, target))
        {
            Retry(() => Directory.Move(source, target));
            return;
        }
        Retry(() =>
        {
            try
            {
                CopyDirectory(source, target);
            }
            catch (Exception) when (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
                throw;
            }
        });
        try
        {
            Retry(() => Directory.Delete(source, recursive: true));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Dossier de session copié dans {target}, original non supprimé : {source}", exception);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }
}
