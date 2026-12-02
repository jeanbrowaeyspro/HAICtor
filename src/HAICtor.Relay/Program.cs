using System.Text;
using HAICtor.Core.Diagnostics;
using HAICtor.Core.Relay;

namespace HAICtor.Relay;

/// <summary>
/// Appelé par Claude Code dans une session lancée par HAICtor : "status" pour la barre d'état, "hook" pour les hooks.
/// Lit l'entrée JSON sur l'entrée standard et l'enregistre dans le dossier de la session pour HAICtor.
/// Ne fait jamais échouer Claude Code : code de sortie toujours 0, aucune sortie hors de la ligne d'état et de la
/// réponse à une demande d'autorisation donnée dans HAICtor. Une erreur est notée dans le journal du dossier racine du relais.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var root = Root();
        try
        {
            var folder = RelayFiles.SessionFolder(root, Environment.GetEnvironmentVariable(RelayFiles.SessionVariable));
            var input = ReadInput();
            switch (args.FirstOrDefault())
            {
                case RelayFiles.StatusCommand:
                    Status(folder, input);
                    break;
                case RelayFiles.HookCommand:
                    Hook(folder, input);
                    break;
            }
        }
        catch (Exception exception)
        {
            // Dernier recours : Claude Code continue sans HAICtor.
            using var log = new Log(root, "relay");
            Log.Current = log;
            Log.Error($"Relais {args.FirstOrDefault()} en échec", exception);
        }
        return 0;
    }

    private static void Status(string? folder, string input)
    {
        var data = StatusLineData.Parse(input);
        if (folder is not null && data is not null)
            StateFile.Replace(Path.Combine(folder, RelayFiles.StatusFileName), input);
        if (data is not null)
            Write(data.Text());
    }

    /// <summary>
    /// Enregistre le hook. Pause demandée dans HAICtor (<see cref="RelayPause"/>) : un hook d'outil arrête Claude, un
    /// nouveau message ou un redémarrage la retire. Une
    /// demande d'autorisation attend la réponse donnée dans HAICtor (<see cref="PermissionWait"/>).
    /// </summary>
    private static void Hook(string? folder, string input)
    {
        if (folder is null)
            return;
        var now = DateTimeOffset.UtcNow;
        if (RelayEvent.FromHookInput(input, now) is not { } record)
            return;
        var events = Path.Combine(folder, RelayFiles.EventsFileName);
        StateFile.AppendLine(events, record.ToLine());
        if (RelayPause.EndsAt(record))
            RelayPause.Set(folder, false);
        else if (RelayPause.StopsAt(record) && RelayPause.IsRequested(folder))
        {
            StateFile.AppendLine(events, (record with { Event = RelayPause.Event }).ToLine());
            Write(RelayPause.HookOutput());
            return;
        }
        if (RelayPermission.FromHookInput(input, Guid.NewGuid().ToString("N"), now, Environment.ProcessId) is { } request
            && PermissionWait.Wait(folder, request, RelayPermission.MaxWait) is { } output)
            Write(output);
    }

    private static string Root() =>
        Environment.GetEnvironmentVariable(RelayFiles.RootVariable) is { } root && !string.IsNullOrWhiteSpace(root)
            ? root
            : RelayFiles.DefaultRoot();

    private static string ReadInput()
    {
        using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void Write(string text)
    {
        using var output = Console.OpenStandardOutput();
        output.Write(Encoding.UTF8.GetBytes(text));
    }
}
