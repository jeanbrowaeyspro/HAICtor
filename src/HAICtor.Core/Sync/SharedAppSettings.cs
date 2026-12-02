using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Settings;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Sync;

/// <summary>
/// Réglages de HAICtor partagés entre les postes : tous ceux de settings.json, sauf ceux propres au poste (fenêtres,
/// largeur de la barre latérale, dernier dossier, noeuds dépliés, prérequis déjà proposés).
/// </summary>
public static class SharedAppSettings
{
    private static readonly HashSet<string> MachineProperties =
    [
        nameof(AppSettings.Window),
        nameof(AppSettings.SidebarWidth),
        nameof(AppSettings.SettingsWindowSize),
        nameof(AppSettings.LastFolder),
        nameof(AppSettings.ExpandedNodes),
        nameof(AppSettings.PrerequisitesOffered),
    ];

    private static IEnumerable<PropertyInfo> SharedProperties() =>
        typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && !MachineProperties.Contains(p.Name));

    private static string JsonName(PropertyInfo property) => JsonFile.Options.PropertyNamingPolicy!.ConvertName(property.Name);

    /// <summary>Texte JSON des réglages partagés (fin de ligne LF).</summary>
    public static byte[] Export(AppSettings settings)
    {
        var all = JsonSerializer.SerializeToNode(settings, JsonFile.Options)!.AsObject();
        var shared = new JsonObject();
        foreach (var property in SharedProperties())
        {
            var name = JsonName(property);
            if (all[name] is { } value)
                shared[name] = value.DeepClone();
        }
        return Encoding.UTF8.GetBytes(shared.ToJsonString(JsonFile.Options).ReplaceLineEndings("\n") + "\n");
    }

    /// <summary>
    /// Reporte dans <paramref name="target"/> les réglages présents dans le texte reçu ; les autres, et ceux propres au
    /// poste, restent inchangés. Rend faux si le texte est illisible.
    /// </summary>
    public static bool Import(AppSettings target, byte[] json)
    {
        try
        {
            var received = JsonNode.Parse(json)?.AsObject();
            var values = received?.Deserialize<AppSettings>(JsonFile.Options);
            if (received is null || values is null)
                return false;
            foreach (var property in SharedProperties().Where(p => received.ContainsKey(JsonName(p))))
                property.SetValue(target, property.GetValue(values));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }
}
