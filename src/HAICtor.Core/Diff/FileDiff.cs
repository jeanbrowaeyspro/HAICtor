namespace HAICtor.Core.Diff;

/// <summary>Sorte de ligne d'un diff unifié.</summary>
public enum DiffLineKind
{
    /// <summary>Ligne inchangée, présente des deux côtés.</summary>
    Context,
    Added,
    Removed,
    /// <summary>En-tête de bloc (@@ -a,b +c,d @@).</summary>
    Hunk,
    /// <summary>Remarque de git, par exemple l'absence de fin de ligne en fin de fichier.</summary>
    Note,
}

/// <summary>Ligne d'un diff, avec son numéro dans l'ancienne et dans la nouvelle version du fichier.</summary>
public sealed record DiffLine(DiffLineKind Kind, string Text, int? OldNumber = null, int? NewNumber = null)
{
    /// <summary>Ligne de fichier qu'on peut commenter (ajoutée, supprimée ou inchangée).</summary>
    public bool IsCommentable => Kind is DiffLineKind.Context or DiffLineKind.Added or DiffLineKind.Removed;

    /// <summary>Numéro cité dans un commentaire : celui de la nouvelle version, sinon celui de l'ancienne (ligne supprimée).</summary>
    public int? CommentNumber => NewNumber ?? OldNumber;
}

/// <summary>Nature de la modification d'un fichier.</summary>
public enum FileChangeKind
{
    Modified,
    Added,
    Deleted,
    Renamed,
    /// <summary>Fichier non suivi par git (ni commité ni indexé).</summary>
    Untracked,
}

/// <summary>Contenu affichable du diff d'un fichier.</summary>
public enum DiffBody
{
    Text,
    Binary,
    TooLarge,
}

/// <summary>Diff d'un fichier : chemin relatif au dossier de la session (séparateur /), nature et lignes.</summary>
public sealed class FileDiff
{
    public FileDiff(string path, FileChangeKind change, IReadOnlyList<DiffLine> lines, DiffBody body = DiffBody.Text, string? oldPath = null)
    {
        Path = path;
        Change = change;
        Lines = lines;
        Body = body;
        OldPath = oldPath;
        AddedCount = lines.Count(l => l.Kind == DiffLineKind.Added);
        RemovedCount = lines.Count(l => l.Kind == DiffLineKind.Removed);
    }

    public string Path { get; }

    /// <summary>Ancien chemin d'un fichier renommé.</summary>
    public string? OldPath { get; }

    public FileChangeKind Change { get; }

    public DiffBody Body { get; }

    public IReadOnlyList<DiffLine> Lines { get; }

    public int AddedCount { get; }

    public int RemovedCount { get; }

    /// <summary>Même fichier, même modification, mêmes lignes.</summary>
    public bool SameAs(FileDiff other) =>
        Path == other.Path && OldPath == other.OldPath && Change == other.Change && Body == other.Body && Lines.SequenceEqual(other.Lines);
}
