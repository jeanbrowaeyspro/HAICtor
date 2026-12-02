using System.Text.Json;
using HAICtor.Core.Storage;

namespace HAICtor.Core.ClaudeCode;

/// <summary>
/// Fenêtres de compactage automatique de Claude Code (autoCompactWindow, en jetons) : la générale, au premier niveau
/// des réglages, et celles de chaque modèle (modelSettings.&lt;identifiant&gt;.autoCompactWindow), qui l'emportent.
/// </summary>
public sealed record AutoCompactWindows(long? Default, IReadOnlyDictionary<string, long> PerModel)
{
    public static AutoCompactWindows None { get; } = new(null, new Dictionary<string, long>());

    /// <summary>
    /// Fenêtre du modèle (identifiant exact, puis sans suffixe comme "[1m]"), sinon la générale ; null si aucune
    /// n'est fixée.
    /// </summary>
    public long? For(string? modelId)
    {
        if (string.IsNullOrEmpty(modelId))
            return Default;
        if (PerModel.TryGetValue(modelId, out var window))
            return window;
        var bracket = modelId.IndexOf('[');
        return bracket > 0 && PerModel.TryGetValue(modelId[..bracket], out window) ? window : Default;
    }
}

/// <summary>Réglages de Claude Code (settings.json) lus par HAICtor.</summary>
public static class ClaudeSettings
{
    private const string WindowKey = "autoCompactWindow";

    /// <summary>
    /// Fichiers de réglages, du moins prioritaire au plus prioritaire : celui de l'utilisateur, puis ceux du projet
    /// (.claude\settings.json et .claude\settings.local.json).
    /// </summary>
    public static IReadOnlyList<string> Files(string configDirectory, string? projectDirectory)
    {
        var files = new List<string> { Path.Combine(configDirectory, "settings.json") };
        if (projectDirectory is not null)
            files.AddRange([Path.Combine(projectDirectory, ".claude", "settings.json"), Path.Combine(projectDirectory, ".claude", "settings.local.json")]);
        return files;
    }

    /// <summary>
    /// Fenêtres sur lesquelles Claude Code déclenche son compactage automatique, générale et par modèle. Pour chaque
    /// valeur, le fichier le plus prioritaire qui la fixe l'emporte.
    /// </summary>
    public static AutoCompactWindows AutoCompactWindows(string configDirectory, string? projectDirectory)
    {
        long? general = null;
        var perModel = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files(configDirectory, projectDirectory))
        {
            if (JsonFile.TryReadRoot(file) is not { ValueKind: JsonValueKind.Object } root)
                continue;
            if (Window(root) is { } window)
                general = window;
            if (root.TryGetProperty("modelSettings", out var models) && models.ValueKind == JsonValueKind.Object)
                foreach (var model in models.EnumerateObject())
                    if (Window(model.Value) is { } modelWindow)
                        perModel[model.Name] = modelWindow;
        }
        return new AutoCompactWindows(general, perModel);
    }

    private static long? Window(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(WindowKey, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var tokens) && tokens > 0 ? tokens : null;
}
