namespace HAICtor.Core.Storage;

/// <summary>Nature du contenu d'un fichier.</summary>
public static class FileContent
{
    /// <summary>Nombre d'octets examinés au début du contenu.</summary>
    private const int ProbeLength = 8000;

    /// <summary>Binaire : un octet nul dans les premiers octets (comme le fait git).</summary>
    public static bool IsBinary(byte[] content) => Array.IndexOf(content, (byte)0, 0, Math.Min(content.Length, ProbeLength)) >= 0;
}
