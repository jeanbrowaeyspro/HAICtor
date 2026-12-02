using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Relay;

namespace HAICtor.Core.Activity;

/// <summary>Dernière barre d'état d'une session (status.json écrit par HAICtor.Relay) et l'heure où elle a été écrite.</summary>
public sealed record StatusReading(StatusLineData Data, DateTimeOffset At);

public static class StatusFile
{
    /// <summary>
    /// Lit le fichier, sauf s'il n'a pas changé depuis <paramref name="knownAt"/>. Null si le fichier manque,
    /// est illisible (remplacé au même moment) ou n'a pas changé.
    /// </summary>
    public static StatusReading? Read(string path, DateTimeOffset? knownAt = null)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return null;
            var at = new DateTimeOffset(info.LastWriteTimeUtc);
            if (at == knownAt)
                return null;
            if (StatusLineData.Parse(File.ReadAllText(path)) is not { } data)
            {
                FormatDrift.Shared.Report(FunctionFamily.StatusLine, "entrée de la barre d'état illisible");
                return null;
            }
            if (data.Model is null && data.ContextPercent is null)
                FormatDrift.Shared.Report(FunctionFamily.StatusLine, "entrée de la barre d'état sans modèle ni contexte");
            return new StatusReading(data, at);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Barre d'état la plus récente de toutes les sessions sous le dossier racine du relais.</summary>
    public static StatusReading? Latest(string relayRoot)
    {
        if (!Directory.Exists(relayRoot))
            return null;
        try
        {
            return Directory.EnumerateDirectories(relayRoot)
                .Select(folder => Path.Combine(folder, RelayFiles.StatusFileName))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Select(path => Read(path))
                .FirstOrDefault(reading => reading is not null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
