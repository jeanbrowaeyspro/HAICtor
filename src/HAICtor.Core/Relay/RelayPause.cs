using HAICtor.Core.Json;

namespace HAICtor.Core.Relay;

/// <summary>
/// Pause demandée dans HAICtor : tant que le fichier <see cref="FileName"/> est présent dans le dossier de la session,
/// HAICtor.Relay répond aux hooks d'outil (<see cref="StopsAt"/>) d'arrêter Claude, qui s'arrête ainsi avant son
/// prochain outil ou juste après l'outil en cours, sans rien couper au milieu. Le fichier reste après l'arrêt de la
/// session principale, pour arrêter aussi les sous-agents en arrière-plan et le tour relancé par leur fin (sans hook
/// UserPromptSubmit), jusqu'au prochain message ou redémarrage (<see cref="EndsAt"/>). Fichier partagé par les deux projets.
/// </summary>
public static class RelayPause
{
    /// <summary>Fichier de la pause demandée, dans le dossier de la session.</summary>
    public const string FileName = "pause";

    /// <summary>
    /// Événement écrit par le relais quand il arrête Claude : fin du tour de la session principale, que le hook Stop
    /// ne donne pas forcément après un arrêt par un hook.
    /// </summary>
    public const string Event = "Paused";

    /// <summary>Raison affichée par Claude Code à l'arrêt.</summary>
    public const string StopReason = "Pause (HAICtor)";

    private static readonly HashSet<string> Events = ["PreToolUse", "PostToolUse", "PostToolUseFailure"];

    public static string File(string folder) => Path.Combine(folder, FileName);

    /// <summary>
    /// Hook auquel la pause répond : outil, ou fin (ou message) d'un sous-agent remise à la session principale comme
    /// un message, qui la relancerait sinon (relevé le 2026-11-20 : agent arrêté par la pause, puis relancé par
    /// SendMessage).
    /// </summary>
    public static bool StopsAt(RelayEvent hook) => Events.Contains(hook.Event) || hook.IsNotification;

    /// <summary>
    /// Hook qui retire la pause : message de l'utilisateur (envoyé par HAICtor ou tapé dans le terminal), démarrage ou
    /// /clear, mais pas le compactage, qui peut suivre l'arrêt, ni la fin d'un sous-agent.
    /// </summary>
    public static bool EndsAt(RelayEvent hook) =>
        hook.Agent is null && ((hook.Event == "UserPromptSubmit" && !hook.IsNotification)
            || (hook.Event == "SessionStart" && hook.Source != "compact"));

    public static bool IsRequested(string folder) => System.IO.File.Exists(File(folder));

    /// <summary>Demande ou retire la pause ; dossier inaccessible : rien n'est fait.</summary>
    public static void Set(string folder, bool requested)
    {
        try
        {
            if (requested)
            {
                Directory.CreateDirectory(folder);
                System.IO.File.WriteAllText(File(folder), "");
            }
            else
                System.IO.File.Delete(File(folder));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Dossier absent ou verrouillé : la pause n'est pas posée, ou est retirée au prochain essai.
        }
    }

    /// <summary>Sortie du hook qui arrête Claude.</summary>
    public static string HookOutput() => JsonText.Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteBoolean("continue", false);
        writer.WriteString("stopReason", StopReason);
        writer.WriteEndObject();
    });
}
