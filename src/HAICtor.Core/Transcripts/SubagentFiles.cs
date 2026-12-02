using System.Collections.Concurrent;
using System.Text.Json;
using static HAICtor.Core.Json.JsonText;
using static HAICtor.Core.Transcripts.TranscriptJson;

namespace HAICtor.Core.Transcripts;

/// <summary>Description d'un sous-agent lue dans son fichier .meta.json (type d'agent, modèle).</summary>
public sealed record SubagentMeta(string? AgentType, string? Model);

/// <summary>
/// Fichiers propres aux sous-agents d'une session, à côté de son fichier .jsonl :
/// &lt;id session&gt;\subagents\agent-&lt;id agent&gt;.jsonl et agent-&lt;id agent&gt;.meta.json.
/// </summary>
public static class SubagentFiles
{
    private const string FilePrefix = "agent-";
    private const string MetaExtension = ".meta.json";

    /// <summary>Appel d'outil de chaque .meta.json déjà lu : il ne change plus, le relire chaque seconde coûte une lecture par agent.</summary>
    private static readonly ConcurrentDictionary<string, string> ToolUseIds = new();

    /// <summary>Dossier des sous-agents de la session dont <paramref name="transcriptPath"/> est le fichier.</summary>
    public static string Folder(string transcriptPath) =>
        Path.Combine(Path.GetDirectoryName(transcriptPath) ?? "", Path.GetFileNameWithoutExtension(transcriptPath), "subagents");

    /// <summary>
    /// Fichier .jsonl du sous-agent : par son identifiant s'il est connu, sinon par l'appel d'outil qui l'a lancé
    /// (noté dans chaque .meta.json). Null tant que le fichier n'existe pas.
    /// </summary>
    public static string? Find(string folder, SubagentInfo subagent)
    {
        if (subagent.AgentId is { } agentId)
        {
            var path = Path.Combine(folder, FilePrefix + agentId + ".jsonl");
            if (File.Exists(path))
                return path;
        }
        if (!Directory.Exists(folder))
            return null;
        foreach (var meta in Directory.EnumerateFiles(folder, FilePrefix + "*" + MetaExtension))
        {
            if (ToolUseIdOf(meta) == subagent.ToolUseId)
            {
                var path = meta[..^MetaExtension.Length] + ".jsonl";
                if (File.Exists(path))
                    return path;
            }
        }
        return null;
    }

    private static string? ToolUseIdOf(string metaPath)
    {
        if (ToolUseIds.TryGetValue(metaPath, out var cached))
            return cached;
        var toolUseId = ReadMetaField(metaPath, "toolUseId");
        if (toolUseId is not null)
            ToolUseIds[metaPath] = toolUseId;
        return toolUseId;
    }

    /// <summary>Description du sous-agent dont <paramref name="transcriptPath"/> est le fichier .jsonl.</summary>
    public static SubagentMeta ReadMeta(string transcriptPath)
    {
        var meta = Path.ChangeExtension(transcriptPath, null) + MetaExtension;
        return new SubagentMeta(ReadMetaField(meta, "agentType"), ReadMetaField(meta, "model"));
    }

    private static string? ReadMetaField(string metaPath, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(metaPath));
            return Text(document.RootElement, name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
