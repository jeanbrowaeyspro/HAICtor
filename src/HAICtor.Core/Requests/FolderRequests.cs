using HAICtor.Core.Relay;

namespace HAICtor.Core.Requests;

/// <summary>
/// Dossiers où ouvrir une session, demandés par la ligne de commande (<c>HAICtor.exe --dossier "&lt;dossier&gt;"</c>, menu
/// contextuel de l'Explorateur) : un fichier <c>&lt;horodatage&gt;-&lt;guid&gt;.txt</c> par demande, déposé par le
/// lancement qui la reçoit, repris dans l'ordre par l'instance de HAICtor ouverte.
/// </summary>
public sealed class FolderRequests(string directory)
{
    public const string Option = "--dossier";

    /// <summary>Demande plus vieille à la reprise (HAICtor fermé avant de la traiter) : retirée sans session.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(5);

    public string Directory { get; } = directory;

    /// <summary>Dossier demandé par les arguments de la ligne de commande, null sans demande.</summary>
    public static string? FolderIn(IReadOnlyList<string> args)
    {
        var index = args.ToList().FindIndex(a => string.Equals(a, Option, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Count)
            return null;
        // "C:\" donné par l'Explorateur pour une racine de disque : la barre finale échappe le guillemet fermant.
        var folder = args[index + 1].Trim().TrimEnd('"');
        if (folder.EndsWith(':'))
            folder += '\\';
        return folder.Length > 0 ? folder : null;
    }

    public void Post(string folder)
    {
        System.IO.Directory.CreateDirectory(Directory);
        SafeFile.Write(Path.Combine(Directory, $"{DateTime.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.txt"), folder);
    }

    /// <summary>Demandes en attente, les plus anciennes d'abord, retirées du dossier.</summary>
    public IReadOnlyList<string> Take()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];
        var folders = new List<string>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.txt").Order(StringComparer.Ordinal).ToList())
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) <= MaximumAge && File.ReadAllText(file).Trim() is { Length: > 0 } folder)
                    folders.Add(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            SafeFile.TryDelete(file);
        }
        return folders;
    }
}
