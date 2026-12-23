namespace HAICtor.Core.Providers.Common;

/// <summary>Contrôle d'une proposition : <paramref name="Problems"/> la bloquent, les lignes perdues ou en double sont montrées à l'utilisateur.</summary>
public sealed record ProposalCheck(IReadOnlyList<string> Problems, IReadOnlyList<string> MissingLines, IReadOnlyList<string> DuplicatedLines);

/// <summary>
/// Proposition de découpage écrite par un agent : "current" contient la copie des fichiers de consignes du poste,
/// "proposed" ce qui les remplacerait. Un sous-dossier par agent, plus "haictor" pour la source commune.
/// </summary>
public sealed class SplitProposal(string folder)
{
    /// <summary>Sous-dossier de la source commune, à côté de ceux des agents.</summary>
    public const string SourceId = "haictor";

    /// <summary>Demande faite à l'agent (clé de traduction) ; {0} : agents présents.</summary>
    public static readonly string Prompt = """
        Propose how to split my agent instructions into a common part and a part for each agent. Do not modify any file outside the "proposed" folder of the current folder: I will apply the proposal myself in HAICtor.

        "current" contains a copy of my files: "claude" (CLAUDE.md, rules), "codex" and "vibe" (AGENTS.md, hooks), and "haictor" if a common source already exists. Agents present on this computer: {0}. Read all these files, then write in "proposed":
        - "haictor/HAICtor.md": the general instructions that apply to every agent.
        - "haictor/rules/<domain>.md": one rule per domain. Keep the "paths" header of the existing rules as it is.
        - "claude/CLAUDE.md", "codex/AGENTS.md", "vibe/AGENTS.md": only what names a tool, a model or a feature of that agent. No file if there is nothing.
        - "claude/rules/<name>.md": only the rules that make sense for Claude Code alone.
        - "codex/hooks.json" and "vibe/hooks.toml": only if the current file contains a hook that gives the agent the instructions of another agent. Then write the complete file without this hook.

        Rules to follow:
        - Each instruction is written once in all the files. Nothing is lost, reworded or added: move whole lines as they are, HAICtor compares them line by line.
        - Do not write the links to HAICtor.md, HAICtor adds them. Remove the sentences that refer an agent to the files of another agent.
        - An instruction that you hesitate to place, or that contradicts another one: ask me.

        At the end, tell me in a short table what goes where and what you removed, then tell me to read the proposal and apply it in HAICtor, Options, Synchronization tab.
        """.ReplaceLineEndings("\n");

    /// <summary>Longueur à partir de laquelle une ligne présente deux fois est une consigne répétée, pas un titre ou un séparateur.</summary>
    private const int MeaningfulLength = 30;

    public string Folder { get; } = folder;

    public string CurrentFolder => Path.Combine(Folder, "current");

    public string ProposedFolder => Path.Combine(Folder, "proposed");

    /// <summary>L'agent a écrit au moins HAICtor.md.</summary>
    public bool IsReady => File.Exists(Path.Combine(ProposedFolder, SourceId, CommonSource.InstructionsName));

    /// <summary>Fichiers proposés pour un agent ou pour la source : texte par chemin relatif, barres obliques.</summary>
    public Dictionary<string, string> Proposed(string id) => ReadTexts(Path.Combine(ProposedFolder, id));

    /// <summary>Copie des fichiers du poste au moment de la demande.</summary>
    public Dictionary<string, string> Current(string id) => ReadTexts(Path.Combine(CurrentFolder, id));

    public IEnumerable<string> ProposedIds() => Directory.Exists(ProposedFolder)
        ? Directory.EnumerateDirectories(ProposedFolder).Select(path => Path.GetFileName(path))
        : [];

    private static Dictionary<string, string> ReadTexts(string folder)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(folder))
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                files[Path.GetRelativePath(folder, path).Replace('\\', '/')] = File.ReadAllText(path);
        return files;
    }

    /// <summary>Lignes de <paramref name="before"/> absentes de <paramref name="after"/>, et lignes que la proposition répète.</summary>
    public static (List<string> Missing, List<string> Duplicated) Compare(IEnumerable<string> before, IEnumerable<string> after)
    {
        var old = Lines(before);
        var proposed = Lines(after);
        return (old.Keys.Where(line => !proposed.ContainsKey(line)).ToList(),
            proposed.Where(e => e.Value > Math.Max(1, old.GetValueOrDefault(e.Key)) && e.Key.Length >= MeaningfulLength)
                .Select(e => e.Key).ToList());
    }

    /// <summary>Une consigne de <paramref name="first"/> est aussi écrite dans <paramref name="second"/>.</summary>
    public static bool Overlap(IEnumerable<string> first, IEnumerable<string> second)
    {
        var lines = Lines(first);
        return Lines(second).Keys.Any(line => line.Length >= MeaningfulLength && lines.ContainsKey(line));
    }

    /// <summary>Lignes non vides, sans leurs espaces de bord, et leur nombre d'apparitions.</summary>
    private static Dictionary<string, int> Lines(IEnumerable<string> texts)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in texts.SelectMany(text => text.Split('\n')).Select(line => line.Trim()).Where(line => line.Length > 0))
            counts[line] = counts.GetValueOrDefault(line) + 1;
        return counts;
    }
}
