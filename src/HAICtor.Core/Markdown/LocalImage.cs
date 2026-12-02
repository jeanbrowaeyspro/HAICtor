namespace HAICtor.Core.Markdown;

/// <summary>Image d'un message montrée dans le fil : fichier image présent sur le poste, jamais une adresse du web.</summary>
public static class LocalImage
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".ico"];

    /// <summary>
    /// Chemin complet du fichier image désigné par <paramref name="url"/> (chemin absolu ou adresse file://), s'il
    /// existe ; null sinon (adresse du web, chemin relatif, autre type de fichier, fichier absent).
    /// </summary>
    public static string? Path(string url)
    {
        string path;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
            path = uri.LocalPath;
        else if (System.IO.Path.IsPathFullyQualified(url))
            path = url;
        else
            return null;
        return Extensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) && File.Exists(path)
            ? System.IO.Path.GetFullPath(path)
            : null;
    }
}
