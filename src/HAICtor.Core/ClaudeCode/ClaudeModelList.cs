using System.Text.Json;
using HAICtor.Core.Storage;
using HAICtor.Core.Transcripts;

namespace HAICtor.Core.ClaudeCode;

/// <summary>
/// Modèles que Claude Code connaît, lus dans son fichier ".claude.json" (table des prix reçue de son service) : une
/// famille de modèles apparue depuis la version de HAICtor y est trouvée sans mise à jour.
/// </summary>
public static class ClaudeModelList
{
    public const string FileName = ".claude.json";

    /// <summary>
    /// Identifiants des modèles ("claude-opus-5-6") de tous les dossiers de configuration, null si un fichier présent ne se
    /// lit pas (Claude Code l'écrit en ce moment) : la liste précédente est alors à garder.
    /// </summary>
    public static IReadOnlyList<string>? Read(IEnumerable<string> configDirectories)
    {
        var models = new List<string>();
        foreach (var file in configDirectories.Select(FileOf).Where(File.Exists))
        {
            if (JsonFile.TryReadRoot(file) is not { ValueKind: JsonValueKind.Object } root)
                return null;
            if (!root.TryGetProperty(ClaudeCodeFormat.ModelCosts, out var costs))
                continue;
            if (costs.ValueKind == JsonValueKind.Object)
                models.AddRange(costs.EnumerateObject().Select(model => model.Name));
            else if (costs.ValueKind != JsonValueKind.Null)
                FormatDrift.Shared.Report(FunctionFamily.Other, "liste des modèles de .claude.json", costs.ValueKind.ToString());
        }
        return models;
    }

    /// <summary>Fichier à côté du dossier par défaut (%USERPROFILE%), ou dans un dossier choisi par CLAUDE_CONFIG_DIR.</summary>
    private static string FileOf(string configDirectory) =>
        string.Equals(Path.GetFullPath(configDirectory), TranscriptLocator.DefaultConfigDirectory, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetDirectoryName(TranscriptLocator.DefaultConfigDirectory)!, FileName)
            : Path.Combine(configDirectory, FileName);
}
