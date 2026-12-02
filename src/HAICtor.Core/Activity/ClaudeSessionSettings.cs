using System.Text.Json;
using HAICtor.Core.Json;
using HAICtor.Core.Relay;

namespace HAICtor.Core.Activity;

/// <summary>
/// Réglages passés à Claude Code (option --settings) pour les sessions lancées par HAICtor : barre d'état et hooks qui
/// appellent HAICtor.Relay. Ils s'ajoutent à ceux de l'utilisateur sans les modifier, la barre d'état de HAICtor remplaçant
/// la sienne dans ces sessions seulement.
/// </summary>
public static class ClaudeSessionSettings
{
    /// <summary>
    /// Commande lancée par Claude Code, qui passe par Git Bash sous Windows : chemin entre apostrophes,
    /// barres obliques, apostrophe du chemin échappée.
    /// </summary>
    public static string Command(string executable, string argument) =>
        $"'{executable.Replace('\\', '/').Replace("'", @"'\''", StringComparison.Ordinal)}' {argument}";

    /// <summary>
    /// Texte JSON des réglages pour le relais donné. Dictée en mode maintenu, sans envoi (le texte dicté passe par la
    /// saisie de HAICtor), dans la langue <paramref name="language"/> (réglage language de Claude Code, qui règle aussi
    /// la langue des réponses), vide pour celle de Claude Code.
    /// </summary>
    public static string Json(string relayExecutable, string language = "") => JsonText.Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteStartObject("voice");
        writer.WriteBoolean("enabled", true);
        writer.WriteString("mode", "hold");
        writer.WriteBoolean("autoSubmit", false);
        writer.WriteEndObject();
        if (language.Length > 0)
            writer.WriteString("language", language);
        writer.WriteStartObject("statusLine");
        writer.WriteString("type", "command");
        writer.WriteString("command", Command(relayExecutable, RelayFiles.StatusCommand));
        writer.WriteNumber("padding", 0);
        writer.WriteEndObject();

        var hook = Command(relayExecutable, RelayFiles.HookCommand);
        writer.WriteStartObject("hooks");
        foreach (var name in HookActivity.Events)
        {
            writer.WriteStartArray(name);
            writer.WriteStartObject();
            writer.WriteStartArray("hooks");
            writer.WriteStartObject();
            writer.WriteString("type", "command");
            writer.WriteString("command", hook);
            // La demande d'autorisation attend la réponse donnée dans HAICtor (RelayPermission).
            if (name == HookActivity.PermissionRequest)
                writer.WriteNumber("timeout", RelayPermission.HookTimeoutSeconds);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
    }, new JsonWriterOptions { Indented = true, Encoder = JsonText.Encoder });

    /// <summary>
    /// Écrit le fichier de réglages s'il manque ou a changé (relais déplacé par une mise à jour), et rend son chemin.
    /// Null si le relais est absent ou si le fichier ne peut pas être écrit : la session est lancée sans réglages.
    /// </summary>
    public static string? Prepare(string settingsFile, string relayExecutable, string language = "")
    {
        if (!File.Exists(relayExecutable))
            return null;
        var json = Json(relayExecutable, language);
        try
        {
            if (!File.Exists(settingsFile) || File.ReadAllText(settingsFile) != json)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
                File.WriteAllText(settingsFile, json);
            }
            return settingsFile;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
