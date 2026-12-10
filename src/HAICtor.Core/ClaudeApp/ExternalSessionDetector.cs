using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace HAICtor.Core.ClaudeApp;

/// <summary>
/// Dit si une session tourne déjà hors de HAICtor (application Claude, autre terminal) : une même session ne doit
/// jamais tourner à deux endroits à la fois, sinon les deux écrivent dans le même fichier .jsonl.
/// </summary>
public sealed class ExternalSessionDetector
{
    /// <summary>Écriture du fichier .jsonl assez récente pour croire la session encore ouverte ailleurs.</summary>
    public static readonly TimeSpan RecentWrite = TimeSpan.FromSeconds(60);

    /// <summary>Marge entre la dernière activité connue de HAICtor et l'écriture du fichier par Claude Code.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    /// <summary>Lignes de commande des processus de Claude Code en cours ; remplaçable pour les tests.</summary>
    public Func<IEnumerable<string>> CommandLines { get; init; } = ClaudeProcesses.CommandLines;

    /// <summary>Heure courante ; remplaçable pour les tests.</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;

    /// <summary>Fin du fichier .jsonl relue pour trouver le dernier échange horodaté.</summary>
    private const int TailLength = 1024 * 1024;

    /// <summary>
    /// Vrai si un processus de Claude Code a l'identifiant de la session dans sa ligne de commande, ou si son
    /// fichier .jsonl vient de recevoir un échange alors que HAICtor ne l'a pas utilisée.
    /// </summary>
    /// <param name="lastActiveAt">Dernière activité de la session connue de HAICtor.</param>
    public bool IsRunningElsewhere(Guid claudeSessionId, string? transcriptFile, DateTime lastActiveAt)
    {
        var id = claudeSessionId.ToString("D");
        // Copie --fork-session (résumé de fin de tour, question rapide) : n'écrit jamais dans le fichier de la session.
        if (CommandLines().Any(line => line.Contains(id, StringComparison.OrdinalIgnoreCase)
                                       && !line.Contains("--fork-session", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (transcriptFile is null)
            return false;
        try
        {
            var file = new FileInfo(transcriptFile);
            if (!file.Exists)
                return false;
            var writtenAt = file.LastWriteTime;
            // Lignes sans horodatage (écrites par Claude Code en s'arrêtant, titre ajouté par HAICtor) : pas un échange.
            return Now() - writtenAt < RecentWrite && writtenAt > lastActiveAt + Margin
                && LastTimestamp(file) is { } exchangedAt && exchangedAt > lastActiveAt + Margin;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Heure de la dernière ligne horodatée du fichier .jsonl ; null s'il n'existe pas, est illisible ou n'en a pas.</summary>
    public static DateTimeOffset? LastTimestamp(string transcriptFile)
    {
        try
        {
            var file = new FileInfo(transcriptFile);
            return file.Exists ? LastTimestamp(file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Heure de la dernière ligne horodatée du fichier .jsonl ; null s'il n'y en a pas.</summary>
    private static DateTimeOffset? LastTimestamp(FileInfo file)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(Math.Max(0, stream.Length - TailLength), SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = reader.ReadToEnd().Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            try
            {
                using var json = JsonDocument.Parse(lines[i]);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("timestamp", out var timestamp)
                    && timestamp.ValueKind == JsonValueKind.String && timestamp.TryGetDateTimeOffset(out var time))
                    return time;
            }
            catch (JsonException)
            {
                // Ligne vide ou coupée par le début de la lecture.
            }
        }
        return null;
    }
}

/// <summary>Lignes de commande des processus claude et node, lues sans droits d'administrateur.</summary>
internal static class ClaudeProcesses
{
    private const int ProcessCommandLineInformation = 60;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    public static IEnumerable<string> CommandLines()
    {
        List<string> lines = [];
        foreach (var name in new[] { "claude", "node" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (CommandLine(process.Id) is { } line)
                        lines.Add(line);
                }
            }
        }
        return lines;
    }

    private static string? CommandLine(int processId)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            _ = NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out var length);
            if (length <= 0)
                return null;
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, length, out _) != 0)
                    return null;
                // UNICODE_STRING : longueur en octets, puis l'adresse du texte (dans le même tampon).
                var bytes = (ushort)Marshal.ReadInt16(buffer);
                var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, bytes / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information, int length, out int returnLength);
}
