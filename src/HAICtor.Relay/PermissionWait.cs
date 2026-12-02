using System.Diagnostics;
using HAICtor.Core.Relay;

namespace HAICtor.Relay;

/// <summary>
/// Fait attendre une demande d'autorisation (<see cref="RelayPermission"/>) jusqu'à la réponse d'HAICtor : la demande est
/// écrite dans le dossier de la session, la réponse cherchée toutes les 100 ms. Sans réponse (demande effacée par
/// HAICtor, attente trop longue), aucune décision : Claude Code pose sa question dans le terminal.
/// </summary>
internal static class PermissionWait
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Sortie du hook à rendre à Claude Code, ou null pour le laisser demander lui-même.</summary>
    public static string? Wait(string folder, RelayPermission request, TimeSpan maxWait)
    {
        var requestFile = RelayPermission.RequestFile(folder, request.Id);
        var answerFile = RelayPermission.AnswerFile(folder, request.Id);
        StateFile.Replace(requestFile, request.ToJson());
        try
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < maxWait)
            {
                if (ReadAnswer(answerFile) is { } answer)
                    return request.HookOutput(answer);
                if (!File.Exists(requestFile))
                    return null;
                Thread.Sleep(PollInterval);
            }
            return null;
        }
        finally
        {
            SafeFile.TryDelete(requestFile);
            SafeFile.TryDelete(answerFile);
        }
    }

    private static PermissionAnswer? ReadAnswer(string path)
    {
        try
        {
            return File.Exists(path) ? RelayPermission.ReadAnswer(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Fichier en cours de remplacement : relu au tour suivant.
            return null;
        }
    }
}
