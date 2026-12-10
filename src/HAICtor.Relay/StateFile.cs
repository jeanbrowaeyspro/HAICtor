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
        Retry(path, () => SafeFile.Write(path, content));
    }

    /// <summary>Ajoute une ligne entière en une seule écriture, seul écrivain du fichier pendant l'ajout.</summary>
    public static void AppendLine(string path, string line)
    {
        var bytes = Utf8.GetBytes(line + "\n");
        Retry(path, () =>
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
            stream.Write(bytes);
        });
    }

    /// <summary>Crée le dossier de <paramref name="path"/>, puis fait l'écriture, avec nouvelles tentatives si le fichier est occupé.</summary>
    private static void Retry(string path, Action action)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < Attempts)
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }
}
