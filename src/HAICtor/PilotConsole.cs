using System.Runtime.InteropServices;
using System.Text.Json;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Localization;
using HAICtor.Core.Requests;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;
using HAICtor.Dialogs;

namespace HAICtor;

/// <summary>
/// Commandes de pilotage reçues en arguments (<c>--sessions</c>, <c>--afficher</c>...) : la demande est déposée dans
/// le canal des demandes de session, sa réponse attendue puis imprimée sur la console du demandeur. Aucune fenêtre ne
/// s'ouvre et l'instance unique n'est pas touchée.
/// </summary>
internal static class PilotConsole
{
    private const int AttachParentProcess = -1;

    /// <summary>Réponse attendue au plus tard : le canal lit les demandes chaque seconde.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Une synchronisation passe par GitHub : réponse attendue plus longtemps.</summary>
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(110);

    /// <summary>Signe de vie plus vieux : HAICtor est fermé ou n'accepte plus les demandes.</summary>
    private static readonly TimeSpan HeartbeatMaxAge = TimeSpan.FromSeconds(15);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    /// <summary>Version de cet exe, imprimée sans contacter HAICtor ; rend le code de sortie.</summary>
    public static int PrintVersion()
    {
        AttachConsole(AttachParentProcess);
        Console.WriteLine(AboutContent.Version);
        return 0;
    }

    /// <summary>Dépose la demande, attend la réponse et l'imprime ; rend le code de sortie.</summary>
    public static int Run(AppPaths paths, PilotCommand command)
    {
        AttachConsole(AttachParentProcess);
        Localizer.Instance.SetLanguage(AppSettings.Load(paths).Language);
        var directory = paths.SessionRequestsDirectory;
        if (!AcceptsRequests(directory))
        {
            Console.Error.WriteLine(Localizer.Instance["HAICtor is not running or does not accept session requests"]);
            return 1;
        }
        var id = Guid.NewGuid();
        var requestFile = Path.Combine(directory, id + ".json");
        try
        {
            File.WriteAllText(requestFile + ".tmp", JsonSerializer.Serialize(PilotCommands.RequestOf(command)));
            File.Move(requestFile + ".tmp", requestFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(requestFile + ".tmp");
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        var answerFile = Path.Combine(directory, id + ".reponse.json");
        var deadline = DateTime.UtcNow + (command.Action == PilotCommands.SyncAction ? SyncTimeout : AnswerTimeout);
        while (DateTime.UtcNow < deadline)
        {
            if (TryReadAnswer(answerFile, out var answer))
            {
                TryDelete(answerFile);
                return Print(command, answer);
            }
            Thread.Sleep(200);
        }
        TryDelete(requestFile);
        Console.Error.WriteLine(Localizer.Instance["No answer from HAICtor"]);
        return 1;
    }

    /// <summary>
    /// Synchronise et imprime le bilan ; rend le code de sortie. HAICtor ouvert : c'est lui qui synchronise, deux
    /// programmes ne travaillent jamais dans le même clone. Fermé : cet exe le fait, sans fenêtre.
    /// </summary>
    public static async Task<int> SynchronizeAsync(AppPaths paths, PilotCommand command)
    {
        if (AcceptsRequests(paths.SessionRequestsDirectory))
            return await Task.Run(() => Run(paths, command));
        AttachConsole(AttachParentProcess);
        var settings = AppSettings.Load(paths);
        Localizer.Instance.SetLanguage(settings.Language);
        if (SingleInstance.IsRunning())
        {
            Console.Error.WriteLine(Localizer.Instance["HAICtor is open but does not accept requests: synchronize from its options."]);
            return 1;
        }
        try
        {
            var (succeeded, message) = await Sync.ConfigSyncSetup.SyncOnceAsync(paths, settings);
            (succeeded ? Console.Out : Console.Error).WriteLine(message);
            return succeeded ? 0 : 1;
        }
        catch (Exception exception)
        {
            Log.Error("Synchronisation par la ligne de commande en échec", exception);
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static bool AcceptsRequests(string directory)
    {
        var heartbeat = Path.Combine(directory, SessionRequestChannel.HeartbeatName);
        return File.Exists(heartbeat) && DateTime.UtcNow - File.GetLastWriteTimeUtc(heartbeat) <= HeartbeatMaxAge;
    }

    /// <summary>Réponse lue d'un coup (écrite par renommage) ; faux tant qu'elle n'est pas là ou lisible.</summary>
    private static bool TryReadAnswer(string path, out JsonElement answer)
    {
        answer = default;
        if (!File.Exists(path))
            return false;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            answer = document.RootElement.Clone();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>Ce que la commande attend dans la réponse, imprimé sur la console ; rend le code de sortie.</summary>
    private static int Print(PilotCommand command, JsonElement answer)
    {
        var ok = answer.TryGetProperty("ok", out var okValue) && okValue.ValueKind == JsonValueKind.True;
        var message = Text(answer, "message");
        if (!ok)
        {
            Console.Error.WriteLine(message);
            return 1;
        }
        if (command.Action == "ListSessions"
            && answer.TryGetProperty("sessions", out var sessions)
            && sessions.ValueKind == JsonValueKind.Array
            && sessions.GetArrayLength() > 0)
        {
            foreach (var session in sessions.EnumerateArray())
                Console.WriteLine($"{Text(session, "title")} | {Text(session, "id")} | {Text(session, "project")} | {Text(session, "state")}");
        }
        else if (command.Action == "LastMessage" && answer.TryGetProperty("text", out var text))
        {
            Console.WriteLine(text.GetString());
        }
        else
        {
            Console.WriteLine(message);
        }
        return 0;
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static void TryDelete(string path)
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
