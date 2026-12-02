using System.Text.RegularExpressions;
using HAICtor.Core.Chat.Input;

namespace HAICtor.Core.Chat.QuickActions;

/// <summary>Origine d'une commande personnalisée, dans l'ordre du menu des actions rapides.</summary>
public enum CustomCommandOrigin
{
    /// <summary>Commandes de l'utilisateur (commands du dossier de config de Claude Code).</summary>
    Personal,

    /// <summary>Commandes du projet (.claude\commands du dossier de la session).</summary>
    Project,

    /// <summary>Commandes d'un plugin installé et activé, modifiables si son dépôt accepte un envoi du compte GitHub.</summary>
    Plugin,
}

/// <summary>Commande "/" de Claude Code écrite dans un fichier Markdown.</summary>
/// <param name="Plugin">Nom du plugin d'une commande de plugin, préfixe de son appel.</param>
/// <param name="Marketplace">Marketplace du plugin.</param>
/// <param name="Writable">Commande de plugin dont le dépôt accepte un envoi du compte GitHub connecté.</param>
public sealed record CustomCommand(
    string Name, string Description, string File, CustomCommandOrigin Origin, string? Plugin = null, string? Marketplace = null, bool Writable = false)
{
    /// <summary>Texte envoyé à Claude Code ("/nom", ou "/plugin:nom").</summary>
    public string Invocation => "/" + (Plugin is null ? "" : Plugin + ":") + Name;

    /// <summary>Commande personnelle, de projet, ou d'un plugin modifiable : modifiable, déplaçable et supprimable.</summary>
    public bool IsEditable => Origin != CustomCommandOrigin.Plugin || Writable;
}

/// <summary>
/// Commandes personnalisées de Claude Code (fichiers commands\*.md) : lecture pour le menu des actions rapides,
/// écriture des commandes personnelles et de projet. Rien de propre à un utilisateur : les dossiers viennent du
/// dossier de config de Claude Code et du dossier de la session.
/// </summary>
public static partial class CustomCommands
{
    private const string Folder = "commands";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex NamePattern();

    /// <summary>Nom accepté pour un fichier de commande : minuscules, chiffres et tirets.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>
    /// Commandes disponibles : personnelles, du projet, puis des plugins activés, chacune triée par nom. Celles qui ne
    /// s'appellent pas par "/" (user-invocable: false) sont écartées.
    /// </summary>
    public static IReadOnlyList<CustomCommand> Read(string configDirectory, string? projectDirectory)
    {
        var commands = new List<CustomCommand>();
        commands.AddRange(ReadFolder(configDirectory, CustomCommandOrigin.Personal, null, null));
        if (ProjectConfig(configDirectory, projectDirectory) is { } project)
            commands.AddRange(ReadFolder(project, CustomCommandOrigin.Project, null, null));
        foreach (var (name, marketplace, folder) in SlashCommandCatalog.EnabledPlugins(configDirectory, projectDirectory)
                     .OrderBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase))
            commands.AddRange(ReadFolder(folder, CustomCommandOrigin.Plugin, name, marketplace));
        return commands;
    }

    /// <summary>Commandes dont le nom d'appel ou la description contient la recherche (toutes si elle est vide).</summary>
    public static IReadOnlyList<CustomCommand> Matching(IReadOnlyList<CustomCommand> commands, string query)
    {
        query = query.Trim();
        return query.Length == 0
            ? commands
            : commands.Where(command => command.Invocation.Contains(query, StringComparison.OrdinalIgnoreCase)
                || command.Description.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Dossier où s'écrit une commande personnelle (dossier de config) ou de projet (.claude du projet). Null pour un
    /// projet inconnu ou dont le dossier .claude est celui de la config (session ouverte dans le dossier personnel).
    /// </summary>
    public static string? FolderOf(CustomCommandOrigin origin, string configDirectory, string? projectDirectory) => origin switch
    {
        CustomCommandOrigin.Personal => Path.Combine(configDirectory, Folder),
        CustomCommandOrigin.Project when ProjectConfig(configDirectory, projectDirectory) is { } project => Path.Combine(project, Folder),
        _ => null,
    };

    /// <summary>Instructions d'une commande : le texte qui suit son en-tête.</summary>
    public static string Instructions(CustomCommand command) => FrontMatter.Body(command.File);

    /// <summary>
    /// Écrit la commande <paramref name="name"/> dans <paramref name="folder"/> (fichier temporaire puis remplacement).
    /// Nouvelle commande : en-tête avec sa description et disable-model-invocation: true, pour qu'elle ne soit pas
    /// chargée dans le contexte entre deux usages. Commande modifiée (<paramref name="replacing"/>) : les autres clés
    /// de son en-tête sont gardées, l'ancien fichier est retiré si elle change de nom. Rend le fichier écrit.
    /// </summary>
    /// <exception cref="ArgumentException">Nom refusé.</exception>
    /// <exception cref="InvalidOperationException">Une autre commande porte déjà ce nom dans ce dossier.</exception>
    public static string Save(string folder, string name, string description, string instructions, CustomCommand? replacing = null) =>
        Write(folder, name, description, instructions, replacing?.File, replacing?.File);

    /// <summary>
    /// Écrit la commande comme <see cref="Save"/> : en-tête repris de <paramref name="headerFile"/> s'il est donné, et
    /// <paramref name="replacedFile"/> (fichier de la même commande dans ce dossier) retiré s'il change de nom.
    /// </summary>
    public static string Write(string folder, string name, string description, string instructions, string? headerFile, string? replacedFile)
    {
        var file = Target(folder, name, replacedFile);
        var header = headerFile is null
            ? ["disable-model-invocation: true"]
            : HeaderLines(headerFile).Where(line => !IsKey(line, "description")).ToList();
        var oneLine = string.Join(" ", description.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var lines = new List<string> { "---", "description: " + FrontMatter.Quote(oneLine) };
        lines.AddRange(header);
        lines.Add("---");
        lines.Add("");
        lines.AddRange(instructions.Trim().ReplaceLineEndings("\n").Split('\n'));

        Replace(file, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        if (replacedFile is not null && !SameFile(replacedFile, file))
            File.Delete(replacedFile);
        return file;
    }

    /// <summary>Copie tel quel le fichier d'une commande dans <paramref name="folder"/>, sous le nom donné. Rend le fichier écrit.</summary>
    /// <exception cref="InvalidOperationException">Une autre commande porte déjà ce nom dans ce dossier.</exception>
    public static string Copy(string source, string folder, string name)
    {
        var file = Target(folder, name, null);
        Directory.CreateDirectory(folder);
        File.Copy(source, file + ".tmp", overwrite: true);
        File.Move(file + ".tmp", file, overwrite: true);
        return file;
    }

    /// <summary>Fichier de la commande <paramref name="name"/> dans <paramref name="folder"/>, refusé s'il est pris par une autre.</summary>
    private static string Target(string folder, string name, string? replacedFile)
    {
        if (!IsValidName(name))
            throw new ArgumentException("Invalid command name", nameof(name));
        var file = Path.Combine(folder, name + ".md");
        if (File.Exists(file) && (replacedFile is null || !SameFile(replacedFile, file)))
            throw new InvalidOperationException("A command with this name already exists");
        return file;
    }

    private static bool SameFile(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>Écriture dans un fichier temporaire puis remplacement.</summary>
    private static void Replace(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, file, overwrite: true);
    }

    /// <summary>Lignes de l'en-tête d'un fichier, sans les "---", vide s'il n'en a pas.</summary>
    private static List<string> HeaderLines(string file)
    {
        try
        {
            var lines = File.ReadAllLines(file);
            return lines.Length > 0 && lines[0].Trim() == "---"
                ? lines.Skip(1).TakeWhile(line => line.Trim() != "---").ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsKey(string line, string key) =>
        line.StartsWith(key, StringComparison.OrdinalIgnoreCase) && line.AsSpan(key.Length).TrimStart().StartsWith(":");

    private static string? ProjectConfig(string configDirectory, string? projectDirectory)
    {
        if (projectDirectory is null)
            return null;
        var project = Path.Combine(projectDirectory, ".claude");
        return string.Equals(Path.GetFullPath(project).TrimEnd('\\'), Path.GetFullPath(configDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? null
            : project;
    }

    private static IEnumerable<CustomCommand> ReadFolder(string folder, CustomCommandOrigin origin, string? plugin, string? marketplace)
    {
        var commands = Path.Combine(folder, Folder);
        if (!Directory.Exists(commands))
            return [];
        return SlashCommandCatalog.SafeEnumerate(() => Directory.EnumerateFiles(commands, "*.md", SearchOption.AllDirectories))
            .Select(file => (File: file, Description: SlashCommandCatalog.Describe(file)))
            .Where(command => command.Description is not null)
            .Select(command => new CustomCommand(Path.GetFileNameWithoutExtension(command.File), command.Description!, command.File, origin, plugin, marketplace))
            .OrderBy(command => command.Name, StringComparer.OrdinalIgnoreCase);
    }
}
