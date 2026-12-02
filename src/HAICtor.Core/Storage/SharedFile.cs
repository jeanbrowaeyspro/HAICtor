namespace HAICtor.Core.Storage;

/// <summary>Lecture d'un fichier qu'un autre programme (Claude Code) continue d'écrire, de renommer ou de supprimer.</summary>
public static class SharedFile
{
    /// <summary>Ouverture en lecture qui ne gêne ni l'écriture, ni la suppression par l'autre programme.</summary>
    public static FileStream OpenRead(string path, FileOptions options = FileOptions.None) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, options);

    /// <summary>Octets de <paramref name="offset"/> à la fin du flux.</summary>
    public static byte[] ReadFrom(Stream stream, long offset)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        var bytes = new byte[stream.Length - offset];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
