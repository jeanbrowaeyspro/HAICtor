namespace HAICtor.Core.Storage;

/// <summary>Envoi d'un dossier à la Corbeille de Windows : jamais de suppression définitive.</summary>
public interface IRecycleBin
{
    /// <summary>Envoie le dossier et son contenu à la Corbeille. Lève une exception s'il n'a pas pu y aller.</summary>
    void SendToRecycleBin(string folder);
}

/// <summary>Dossiers de projets retirés de la liste : ceux qu'on peut proposer de supprimer du disque, et ceux qui restent.</summary>
/// <param name="Proposed">Dossiers proposés à la suppression (aucun n'est rangé dans un autre).</param>
/// <param name="Kept">Dossiers existants jamais proposés : racine de disque, dossier protégé, dossier qui contient celui d'un projet restant.</param>
public sealed record FolderChoice(IReadOnlyList<string> Proposed, IReadOnlyList<string> Kept);

/// <summary>
/// Choix des dossiers de projets à proposer à la suppression. Jamais proposés : une racine de disque, un dossier
/// protégé (dossier de l'utilisateur, Documents, Bureau, Windows, Program Files) ou un dossier qui le contient, un
/// dossier qui contient celui d'un projet qui reste dans la liste. Un dossier qui est exactement celui d'un projet
/// restant (projet en double, par exemple dans "Non classées") reste proposé : l'appelant signale ces projets.
/// Un dossier absent du disque est ignoré.
/// </summary>
public sealed class FolderDeletion
{
    private readonly IReadOnlyList<string> _protected;
    private readonly Func<string, bool> _exists;

    /// <param name="protectedFolders">Dossiers jamais proposés, ni ce qui les contient ; par défaut <see cref="DefaultProtectedFolders"/>.</param>
    /// <param name="exists">Test d'existence d'un dossier ; par défaut <see cref="Directory.Exists"/>.</param>
    public FolderDeletion(IEnumerable<string>? protectedFolders = null, Func<string, bool>? exists = null)
    {
        _protected = (protectedFolders ?? DefaultProtectedFolders()).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        _exists = exists ?? Directory.Exists;
    }

    public static IEnumerable<string> DefaultProtectedFolders() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    ];

    /// <param name="folders">Dossiers des projets retirés de la liste.</param>
    /// <param name="remaining">Dossiers des projets qui restent dans la liste.</param>
    public FolderChoice Choose(IEnumerable<string> folders, IEnumerable<string> remaining)
    {
        var others = remaining.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var proposed = new List<string>();
        var kept = new List<string>();
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(FolderPath.Normalize))
        {
            if (proposed.Concat(kept).Any(f => FolderPath.AreSame(f, folder)) || !_exists(folder))
                continue;
            var keep = FolderPath.IsRoot(folder)
                || _protected.Any(f => FolderPath.IsSameOrInside(f, folder))
                || others.Any(f => FolderPath.IsSameOrInside(f, folder) && !FolderPath.AreSame(f, folder));
            (keep ? kept : proposed).Add(folder);
        }
        // Un dossier rangé dans un autre dossier proposé part avec lui.
        proposed.RemoveAll(f => proposed.Any(p => !FolderPath.AreSame(p, f) && FolderPath.IsSameOrInside(f, p)));
        return new(proposed, kept);
    }
}
