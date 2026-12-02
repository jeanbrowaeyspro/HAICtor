namespace HAICtor.Core.Storage;

/// <summary>Chemins de dossiers comparables : complets, sans séparateur final, comparés sans tenir compte de la casse.</summary>
public static class FolderPath
{
    /// <summary>Chemin complet, sans séparateur final (une racine de disque garde le sien : "C:\").</summary>
    public static string Normalize(string folder)
    {
        try
        {
            folder = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
        return folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is { Length: > 0 } trimmed && !trimmed.EndsWith(':')
            ? trimmed
            : folder;
    }

    public static bool AreSame(string first, string second) =>
        string.Equals(Normalize(first), Normalize(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>Vrai si le dossier est le dossier parent lui-même ou s'il est rangé dedans, à n'importe quelle profondeur.</summary>
    public static bool IsSameOrInside(string folder, string parent)
    {
        var child = Normalize(folder);
        var ancestor = Normalize(parent);
        if (string.Equals(child, ancestor, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = Path.EndsInDirectorySeparator(ancestor) ? ancestor : ancestor + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Vrai pour une racine de disque ("C:\") ou de partage réseau ("\\serveur\partage").</summary>
    public static bool IsRoot(string folder)
    {
        var normalized = Normalize(folder);
        return Path.GetPathRoot(normalized) is { Length: > 0 } root && AreSame(root, normalized);
    }
}
