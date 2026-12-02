using System.Text;
using HAICtor.Core.Relay;

namespace HAICtor.Relay;

/// <summary>
/// Écritures dans les fichiers d'état d'une session, sûres face à un lecteur (HAICtor) ou à un autre relais lancé
/// en même temps : remplacement atomique, ajout de ligne avec nouvelles tentatives si le fichier est occupé.
/// </summary>
internal static class StateFile
{
    private const int Attempts = 20;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(10);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Remplace tout le contenu du fichier d'un coup (fichier temporaire puis renommage).</summary>
    public static void Replace(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Retry(() => SafeFile.Write(path, content));
    }

    /// <summary>Ajoute une ligne entière en une seule écriture, seul écrivain du fichier pendant l'ajout.</summary>
    public static void AppendLine(string path, string line)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = Utf8.GetBytes(line + "\n");
        Retry(() =>
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
            stream.Write(bytes);
        });
    }

    private static void Retry(Action action)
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
            catch (UnauthorizedAccessException) when (attempt < Attempts)
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }
}
