namespace HAICtor.Core.Providers.Common;

/// <summary>
/// Claude Code : import de HAICtor.md dans CLAUDE.md, et un fichier de renvoi dans rules, une ligne d'import par règle.
/// Les filtres par chemin restent dans l'en-tête des règles de la source : Claude Code les applique à la règle importée.
/// Une règle importée depuis CLAUDE.md serait au contraire chargée dans toutes les sessions.
/// </summary>
public sealed class ClaudeLink(CommonSource source, string configDirectory) : AgentLink(source, configDirectory)
{
    public const string InstructionsFile = "CLAUDE.md";

    /// <summary>Fichier de renvoi vers les règles, tenu à jour par HAICtor.</summary>
    public const string IndexFile = "rules/haictor.md";

    private const string IndexHeader = "<!-- Written by HAICtor: rules of the common source, one import per line. -->";

    public override string Id => "claude";

    public override string Name => "Claude Code";

    public override string PluginDirectory => "skills";

    public override bool TogglesPlugins => true;

    public string InstructionsImport => ImportOf(Source.InstructionsFile);

    /// <summary>Import "@~/..." : les espaces du chemin sont précédés d'une barre oblique inverse.</summary>
    private string ImportOf(string path) => "@" + Source.Portable(path).Replace(" ", "\\ ");

    public override IReadOnlyList<string> Files()
    {
        var rules = PathOf("rules");
        if (!Directory.Exists(rules))
            return [InstructionsFile];
        return
        [
            InstructionsFile,
            .. Directory.EnumerateFiles(rules, "*.md", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(ConfigDirectory, path).Replace('\\', '/'))
                .Where(relative => !relative.Equals(IndexFile, StringComparison.OrdinalIgnoreCase))
                .OrderBy(relative => relative, StringComparer.OrdinalIgnoreCase),
        ];
    }

    public override bool Accepts(string relative) => relative.Equals(InstructionsFile, StringComparison.OrdinalIgnoreCase)
        || relative.StartsWith("rules/", StringComparison.OrdinalIgnoreCase) && HoldsInstructions(relative)
            && !relative.Equals(IndexFile, StringComparison.OrdinalIgnoreCase);

    public override void Link(IDictionary<string, string> files)
    {
        AddFirstLine(files, InstructionsFile, InstructionsImport);
        if (Index() is { } index)
            files[IndexFile] = index;
        else
            files.Remove(IndexFile);
    }

    /// <summary>Contenu du fichier de renvoi vers les règles, null sans règle dans la source.</summary>
    public string? Index()
    {
        var rules = Source.Rules();
        return rules.Count == 0 ? null : IndexHeader + "\n" + string.Concat(rules.Select(rule => ImportOf(rule) + "\n"));
    }

    /// <summary>
    /// Le fichier de renvoi n'a pas été modifié à la main (seulement des imports de la source) : HAICtor peut le
    /// récrire quand la liste des règles change.
    /// </summary>
    public bool CanRefreshIndex(string? current) => current is null
        || current.Split('\n').Select(line => line.Trim())
            .All(line => line.Length == 0 || line == IndexHeader || line.StartsWith(ImportOf(Source.RulesDirectory) + "/", StringComparison.Ordinal));

    public string? CurrentIndex() => Read(IndexFile);

    protected override IEnumerable<LinkState> Parts()
    {
        yield return PartOf(HasLine(Read(InstructionsFile) ?? "", InstructionsImport));
        var current = CurrentIndex();
        var expected = Index();
        if (current is null && expected is null)
            yield break;
        yield return current is null ? LinkState.Absent
            : current.ReplaceLineEndings("\n") == expected ? LinkState.InPlace : LinkState.Modified;
    }
}
