using System.Text.Json;
using System.Text.Json.Nodes;
using HAICtor.Core.Localization;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Providers.Common;

/// <summary>
/// Codex : hook SessionStart de hooks.json. Codex ne l'exécute qu'une fois approuvé par l'utilisateur, donc AGENTS.md
/// contient aussi une phrase de renvoi vers la source.
/// </summary>
public sealed class CodexLink(CommonSource source, string configDirectory) : HookedAgentLink(source, configDirectory)
{
    private const string HooksFile = "hooks.json";
    private const string EventName = "SessionStart";

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public override string Id => "codex";

    public override string Name => "Codex";

    public override string PluginDirectory => "skills";

    public override IReadOnlyList<string> Files() => [InstructionsFile, HooksFile];

    /// <summary>Phrase de renvoi, sur une ligne.</summary>
    public string Sentence =>
        $"The instructions common to all agents are in `{Source.Portable(Source.InstructionsFile)}`, given by a session start hook. "
        + $"If they are not in your context, read this file before you start, then the rules of `{Source.Portable(Source.RulesDirectory)}` that match your task.";

    public override void Link(IDictionary<string, string> files)
    {
        AddFirstLine(files, InstructionsFile, Sentence);
        var root = Parse(files.TryGetValue(HooksFile, out var text) ? text : null);
        if (root["hooks"] is null)
            root["hooks"] = new JsonObject();
        if (root["hooks"] is not JsonObject hooks || (hooks[EventName] ??= new JsonArray()) is not JsonArray groups)
            throw Unreadable();
        foreach (var group in groups.Where(IsOurGroup).ToList())
            groups.Remove(group);
        groups.Add(Group());
        files[HooksFile] = root.ToJsonString(JsonFile.Options) + "\n";
    }

    private JsonObject Group() => new()
    {
        ["hooks"] = new JsonArray(new JsonObject
        {
            ["type"] = "command",
            ["command"] = Command,
            ["timeout"] = 30,
            // Sans limite : au-delà de 2500 jetons, Codex ne garderait qu'un aperçu.
            ["additionalContextLimit"] = 0,
        }),
    };

    private static bool IsOurGroup(JsonNode? group) => group is not null
        && group["hooks"] is JsonArray hooks && hooks.Any(hook => hook?["command"] is JsonValue command
            && command.TryGetValue<string>(out var text) && IsOurs(text));

    private JsonObject Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        try
        {
            return JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject ?? throw Unreadable();
        }
        catch (JsonException)
        {
            throw Unreadable();
        }
    }

    private CommonSourceException Unreadable() =>
        new(Localizer.Instance.Format("{0} cannot be read: correct it, then try again.", PathOf(HooksFile)));

    protected override IEnumerable<LinkState> Parts()
    {
        yield return PartOf(HasLine(Read(InstructionsFile) ?? "", Sentence));
        yield return HookState();
    }

    private LinkState HookState()
    {
        try
        {
            var groups = (Parse(Read(HooksFile))["hooks"] as JsonObject)?[EventName] as JsonArray;
            var ours = groups?.Where(IsOurGroup).ToList() ?? [];
            return ours.Count == 0 ? LinkState.Absent
                : ours.Count == 1 && JsonNode.DeepEquals(ours[0], Group()) ? LinkState.InPlace : LinkState.Modified;
        }
        catch (CommonSourceException)
        {
            return LinkState.Modified;
        }
    }
}
