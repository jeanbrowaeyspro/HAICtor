using System.Text.Json;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Résumé d'une ligne d'un appel d'outil, à partir de ses paramètres : commande, fichier, motif, adresse ou
/// description selon l'outil, sinon le premier paramètre texte. Sert aux appels d'outils et aux demandes d'autorisation.
/// </summary>
public static class ToolSummary
{
    /// <summary>Longueur au plus d'un résumé.</summary>
    public const int MaxLength = 160;

    /// <summary>Paramètres regardés dans l'ordre, le premier présent donne le résumé.</summary>
    private static readonly string[] PreferredFields =
        ["command", "file_path", "notebook_path", "path", "pattern", "url", "query", "description", "prompt", "skill", "subject"];

    public static string Of(string tool, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return "";
        foreach (var field in PreferredFields)
        {
            if (Text(input, field) is { } value && !string.IsNullOrWhiteSpace(value))
                return OneLine(value);
        }
        foreach (var property in input.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
                return OneLine(text);
        }
        return "";
    }

    /// <summary>Résumé lu dans des paramètres en JSON brut ; vide s'ils sont illisibles.</summary>
    public static string Of(string tool, string? inputJson)
    {
        if (string.IsNullOrWhiteSpace(inputJson))
            return "";
        using var document = TryParse(inputJson);
        return document is null ? "" : Of(tool, document.RootElement);
    }

    /// <summary>Première ligne non vide, raccourcie.</summary>
    private static string OneLine(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        var multiline = text.Trim().Contains('\n');
        if (line.Length > MaxLength)
            return string.Concat(line.AsSpan(0, MaxLength), "...");
        return multiline ? line + " ..." : line;
    }
}
