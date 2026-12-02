namespace HAICtor.Core.Relay;

/// <summary>
/// Écriture et effacement de fichiers que HAICtor et le relais se partagent : remplacement atomique, effacement qui
/// ne plante pas sur un fichier encore ouvert. Fichier partagé par les deux projets.
/// </summary>
internal static class SafeFile
{
    /// <summary>Nom du fichier temporaire d'un remplacement de <paramref name="path"/> (même dossier, nom unique).</summary>
    public static string TemporaryPath(string path) => path + "." + Guid.NewGuid().ToString("N") + ".tmp";

    /// <summary>Remplace tout le contenu du fichier d'un coup (fichier temporaire puis renommage) ; le temporaire ne reste jamais.</summary>
    public static void Write(string path, string content)
    {
        var temporary = TemporaryPath(path);
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    /// <summary>Efface le fichier ; un fichier encore ouvert par l'autre programme est laissé (il l'efface en repartant).</summary>
    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
