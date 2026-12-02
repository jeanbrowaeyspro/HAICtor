namespace HAICtor.Core.Chat;

/// <summary>
/// Dossier des images collées dans la saisie du chat, enregistrées en PNG pour être jointes au message
/// (dossier de l'application, jamais celui du projet). Les fichiers anciens sont supprimés au démarrage.
/// </summary>
public sealed class PastedImageFolder(string directory)
{
    /// <summary>Durée de conservation : la bulle d'un message plus ancien n'affiche plus que le nom de l'image.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    public string Directory { get; } = directory;

    /// <summary>Chemin d'une nouvelle image (dossier créé), horodaté et rendu unique.</summary>
    public string NewFile(DateTime now)
    {
        System.IO.Directory.CreateDirectory(Directory);
        return Path.Combine(Directory, $"image_{now:yyyyMMdd_HHmm}_{Guid.NewGuid().ToString("N")[..6]}.png");
    }

    /// <summary>Supprime les images de plus de <see cref="MaxAge"/> ; un fichier occupé reste pour la fois suivante.</summary>
    public void CleanUp(DateTime now)
    {
        if (!System.IO.Directory.Exists(Directory))
            return;
        foreach (var file in new DirectoryInfo(Directory).EnumerateFiles())
        {
            if (now - file.LastWriteTime <= MaxAge)
                continue;
            try
            {
                file.Delete();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
