using System.Diagnostics;
using HAICtor.Core.Relay;

namespace HAICtor.Core.Activity;

/// <summary>Répond aux demandes d'autorisation d'une session (cartes du chat).</summary>
public interface IPermissionResponder
{
    /// <summary>Réponse donnée dans HAICtor, rendue à Claude Code par le relais.</summary>
    void Answer(RelayPermission request, PermissionAnswer answer);

    /// <summary>Pas de réponse dans HAICtor : Claude Code pose sa question dans le terminal.</summary>
    void Release(RelayPermission request);

    /// <summary>Demande ou retire la pause : Claude s'arrête dès qu'il peut (<see cref="RelayPause"/>).</summary>
    void Pause(bool requested);
}

/// <summary>
/// Côté HAICtor des demandes d'autorisation qu'HAICtor.Relay fait attendre (<see cref="RelayPermission"/>) : lecture des
/// demandes en cours d'un dossier de session, réponse, renvoi vers le terminal.
/// </summary>
public sealed class PermissionRequests(string folder) : IPermissionResponder
{
    public string Folder { get; } = folder;

    /// <summary>
    /// Demandes en cours, de la plus ancienne à la plus récente ; une demande dont le relais ne tourne plus (hook
    /// annulé par Claude Code) est effacée.
    /// </summary>
    public IReadOnlyList<RelayPermission> Read()
    {
        var requests = new List<RelayPermission>();
        string[] files;
        try
        {
            files = Directory.GetFiles(Folder, RelayPermission.FilePrefix + "*");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return requests;
        }
        foreach (var file in files.Where(file => RelayPermission.IsRequestFileName(Path.GetFileName(file))))
        {
            if (ReadFile(file) is not { } request)
                continue;
            if (IsRunning(request.ProcessId))
                requests.Add(request);
            else
                SafeFile.TryDelete(file);
        }
        return requests.OrderBy(request => request.At).ToList();
    }

    public void Answer(RelayPermission request, PermissionAnswer answer)
    {
        try
        {
            SafeFile.Write(RelayPermission.AnswerFile(Folder, request.Id), RelayPermission.AnswerJson(answer));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Relais déjà reparti : la demande a disparu avec lui.
        }
    }

    public void Release(RelayPermission request) => SafeFile.TryDelete(RelayPermission.RequestFile(Folder, request.Id));

    public void Pause(bool requested) => RelayPause.Set(Folder, requested);

    /// <summary>Efface les demandes, réponses et pause laissées par un lancement précédent.</summary>
    public void Clear()
    {
        Pause(false);
        try
        {
            foreach (var file in Directory.GetFiles(Folder, RelayPermission.FilePrefix + "*"))
                SafeFile.TryDelete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Dossier absent ou inaccessible : rien à effacer.
        }
    }

    private static RelayPermission? ReadFile(string path)
    {
        try
        {
            return RelayPermission.FromJson(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

