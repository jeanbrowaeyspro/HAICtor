using System.Text;
using System.Text.Json;
using static HAICtor.Core.Json.JsonText;
using HAICtor.Core.Relay;

namespace HAICtor.Core.Activity;

/// <summary>
/// Réponse donnée dans HAICtor à une demande d'autorisation : Claude Code ne l'écrit pas dans le .jsonl, HAICtor la garde
/// pour la montrer dans le fil à la place de l'appel d'outil concerné.
/// </summary>
/// <param name="RequestId">Demande du relais (<see cref="RelayPermission.Id"/>).</param>
/// <param name="RequestAt">Heure de la demande, juste après l'écriture de l'appel d'outil dans le .jsonl.</param>
/// <param name="At">Heure de la réponse.</param>
/// <param name="Parameters">Paramètres de l'outil comme le fil les écrit, pour retrouver l'appel.</param>
public sealed record PermissionDecision(string RequestId, DateTimeOffset RequestAt, DateTimeOffset At, string Tool, string Summary,
    string Parameters, PermissionChoice Choice)
{
    /// <summary>Clé anglaise du libellé de la réponse, traduite à l'affichage.</summary>
    public string Label => Choice switch
    {
        PermissionChoice.Allow => "Allowed",
        PermissionChoice.AllowAlways => "Always allowed",
        PermissionChoice.AllowSession => "Allowed for this session",
        _ => "Denied",
    };

    public string ToJson() => Write(writer =>
    {
        writer.WriteStartObject();
        writer.WriteString("id", RequestId);
        writer.WriteString("requestAt", RequestAt);
        writer.WriteString("at", At);
        writer.WriteString("tool", Tool);
        writer.WriteString("summary", Summary);
        writer.WriteString("parameters", Parameters);
        writer.WriteString("choice", Choice.ToString());
        writer.WriteEndObject();
    });

    /// <summary>Réponse relue sur une ligne du journal, ou null si elle est illisible.</summary>
    public static PermissionDecision? FromJson(string json)
    {
        using var document = TryParse(json);
        if (document is null)
            return null;
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || Text(root, "id") is not { } id || Text(root, "tool") is not { } tool
            || !Enum.TryParse<PermissionChoice>(Text(root, "choice"), out var choice)
            || !root.TryGetProperty("requestAt", out var requestAt) || !requestAt.TryGetDateTimeOffset(out var requestTime)
            || !root.TryGetProperty("at", out var at) || !at.TryGetDateTimeOffset(out var time))
            return null;
        return new PermissionDecision(id, requestTime, time, tool, Text(root, "summary") ?? "", Text(root, "parameters") ?? "", choice);
    }

}

/// <summary>
/// Journal des réponses données dans HAICtor (<see cref="PermissionDecision"/>), une ligne JSON par réponse, dans le
/// dossier du relais de la session : il survit à l'arrêt de la session et à la fermeture d'HAICtor.
/// </summary>
public sealed class PermissionDecisionLog(string folder)
{
    public const string FileName = "decisions.jsonl";

    public string Path { get; } = System.IO.Path.Combine(folder, FileName);

    /// <summary>Réponses lues, de la plus ancienne à la plus récente ; vide sans journal.</summary>
    public IReadOnlyList<PermissionDecision> Read()
    {
        try
        {
            return File.Exists(Path)
                ? File.ReadLines(Path).Select(PermissionDecision.FromJson).OfType<PermissionDecision>().ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Append(PermissionDecision decision)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.AppendAllText(Path, decision.ToJson() + "\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Journal inaccessible : la réponse reste affichée jusqu'à la relecture du fil.
        }
    }
}
