namespace HAICtor.Core.Requests;

/// <summary>Commande de pilotage passée en arguments à HAICtor.exe : action du canal de demandes et ses paramètres.</summary>
public sealed record PilotCommand(string Action, Guid? SessionId, string? Title, string? Prompt);

/// <summary>
/// Options de pilotage de HAICtor.exe, traduites en demande du canal des sessions (<see cref="SessionRequestChannel"/>) :
/// l'instance lancée dépose la demande, attend la réponse et l'imprime sur sa console, sans ouvrir de fenêtre.
/// </summary>
public static class PilotCommands
{
    public const string VersionOption = "--version";
    public const string SessionsOption = "--sessions";
    public const string ShowOption = "--afficher";
    public const string LastMessageOption = "--dernier-message";
    public const string PromptOption = "--prompt";
    public const string DashboardOption = "--tableau-de-bord";
    public const string SyncOption = "--sync";

    /// <summary>Action de <see cref="SyncOption"/>, faite par l'exe lancé lui-même quand HAICtor est fermé.</summary>
    public const string SyncAction = "Synchronize";

    /// <summary>Nom du demandeur dans les demandes déposées par la ligne de commande.</summary>
    public const string Origin = "CommandLine";

    /// <summary>Vrai si les arguments demandent la version de l'exe, imprimée sans contacter HAICtor.</summary>
    public static bool IsVersion(IReadOnlyList<string> args) =>
        args.Any(arg => string.Equals(arg, VersionOption, StringComparison.OrdinalIgnoreCase));

    /// <summary>Commande de pilotage dans les arguments, null pour un lancement normal.</summary>
    public static PilotCommand? Parse(IReadOnlyList<string> args)
    {
        for (var index = 0; index < args.Count; index++)
        {
            var arg = args[index];
            if (string.Equals(arg, SessionsOption, StringComparison.OrdinalIgnoreCase))
                return new PilotCommand("ListSessions", null, null, null);
            if (string.Equals(arg, DashboardOption, StringComparison.OrdinalIgnoreCase))
                return new PilotCommand("ShowDashboard", null, null, null);
            if (string.Equals(arg, SyncOption, StringComparison.OrdinalIgnoreCase))
                return new PilotCommand(SyncAction, null, null, null);
            if (string.Equals(arg, ShowOption, StringComparison.OrdinalIgnoreCase))
                return Ref("ShowSession", Value(args, index + 1));
            if (string.Equals(arg, LastMessageOption, StringComparison.OrdinalIgnoreCase))
                return Ref("LastMessage", Value(args, index + 1));
            if (string.Equals(arg, PromptOption, StringComparison.OrdinalIgnoreCase))
                return Ref("SendPrompt", Value(args, index + 1), Value(args, index + 2));
        }
        return null;
    }

    /// <summary>Champs de la demande JSON du canal pour cette commande.</summary>
    public static Dictionary<string, string> RequestOf(PilotCommand command)
    {
        var request = new Dictionary<string, string>
        {
            ["action"] = command.Action,
            ["origin"] = Origin,
            ["machine"] = Environment.MachineName,
        };
        if (command.SessionId is { } id)
            request["sessionId"] = id.ToString();
        if (command.Title is { Length: > 0 } title)
            request["title"] = title;
        if (command.Prompt is { } prompt)
            request["prompt"] = prompt;
        return request;
    }

    /// <summary>Argument à <paramref name="index"/>, vide s'il n'existe pas (la demande sera refusée).</summary>
    private static string Value(IReadOnlyList<string> args, int index) =>
        index < args.Count ? args[index] : "";

    /// <summary>Session désignée par un identifiant (guid) ou par son titre.</summary>
    private static PilotCommand Ref(string action, string value, string? prompt = null)
    {
        var id = Guid.TryParse(value, out var parsed) ? parsed : (Guid?)null;
        return new PilotCommand(action, id, id is null ? value : null, prompt);
    }
}
