using System.Text.RegularExpressions;
using HAICtor.Core.Localization;

namespace HAICtor.Core.Providers.Common;

/// <summary>Mistral Vibe : hook session_start de hooks.toml, écrit entre deux repères. AGENTS.md garde la partie propre à Vibe.</summary>
public sealed partial class VibeLink(CommonSource source, string configDirectory) : HookedAgentLink(source, configDirectory)
{
    private const string HooksFile = "hooks.toml";
    private const string Start = "# HAICtor: start of the common instructions hook";
    private const string End = "# HAICtor: end of the common instructions hook";

    public override string Id => "vibe";

    public override string Name => "Mistral Vibe";

    public override string PluginDirectory => "plugins";

    public override IReadOnlyList<string> Files() => [InstructionsFile, HooksFile];

    /// <summary>Déclaration du hook. La commande ne contient ni barre oblique inverse ni autre caractère à échapper que ses guillemets.</summary>
    private string Block => $"""
        {Start}
        [[hooks]]
        name = "haictor-common-instructions"
        type = "session_start"
        command = "{Command.Replace("\"", "\\\"")}"
        timeout = 30.0
        description = "HAICtor common instructions"
        {End}
        """.ReplaceLineEndings("\n");

    public override void Link(IDictionary<string, string> files)
    {
        var text = files.TryGetValue(HooksFile, out var current) ? current : "";
        if (InlineHooks().IsMatch(text))
            throw new CommonSourceException(Localizer.Instance.Format(
                "{0} declares its hooks in a list: write them as [[hooks]] blocks, then try again.", PathOf(HooksFile)));
        var newLine = text.Contains("\r\n") ? "\r\n" : "\n";
        var kept = OurBlock().Replace(text, "").TrimEnd();
        files[HooksFile] = (kept.Length == 0 ? "" : kept + newLine + newLine) + Block.ReplaceLineEndings(newLine) + newLine;
    }

    protected override IEnumerable<LinkState> Parts()
    {
        var text = (Read(HooksFile) ?? "").ReplaceLineEndings("\n");
        yield return text.Contains(Block + "\n") ? LinkState.InPlace
            : text.Contains(Start) || IsOurs(text) ? LinkState.Modified : LinkState.Absent;
    }

    [GeneratedRegex(@"^[ \t]*hooks[ \t]*=", RegexOptions.Multiline)]
    private static partial Regex InlineHooks();

    [GeneratedRegex(@"^" + Start + @".*?^" + End + @"[ \t]*\r?\n?", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex OurBlock();
}
