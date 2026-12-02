using HAICtor.Core.Sync;

namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Recherche d'un programme dans un PATH donné et construction de la commande qui le lance.
/// Le PATH est relu dans le registre (machine puis utilisateur) : un outil installé pendant que
/// HAICtor tourne est trouvé sans redémarrer HAICtor.
/// </summary>
public sealed class ExecutableLocator(Func<string> pathProvider, Func<string, bool>? fileExists = null)
{
    private static readonly string[] Extensions = [".exe", ".cmd", ".bat", ".com"];

    private readonly Func<string, bool> _fileExists = fileExists ?? File.Exists;

    /// <summary>PATH à jour : machine et utilisateur lus dans le registre, puis celui du processus.</summary>
    public static string RegistryPath()
    {
        var parts = new[]
        {
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine),
            Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH"),
        };
        var directories = parts
            .Where(p => !string.IsNullOrEmpty(p))
            .SelectMany(p => Environment.ExpandEnvironmentVariables(p!).Split(';'))
            .Select(d => d.Trim())
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return string.Join(';', directories);
    }

    public static ExecutableLocator FromRegistry() => new(RegistryPath);

    /// <summary>PATH transmis aux programmes lancés.</summary>
    public string CurrentPath => pathProvider();

    /// <summary>Chemin complet du programme, cherché tel quel s'il est rooté, sinon dans chaque dossier du PATH.</summary>
    public string? Find(string program)
    {
        var expanded = Environment.ExpandEnvironmentVariables(program);
        if (Path.IsPathRooted(expanded))
            return Candidates(expanded).FirstOrDefault(_fileExists);
        foreach (var directory in CurrentPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] files;
            try
            {
                files = Candidates(Path.Combine(directory, expanded)).ToArray();
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (files.FirstOrDefault(_fileExists) is { } found)
                return found;
        }
        return null;
    }

    private static IEnumerable<string> Candidates(string path) =>
        Path.HasExtension(path) && Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            ? [path]
            : Extensions.Select(ext => path + ext);

    /// <summary>Requête de lancement : un script .cmd / .bat passe par l'interpréteur de commandes.</summary>
    public ProcessRequest Request(string file, string arguments, TimeSpan timeout)
    {
        return CommandLine.IsScript(file)
            ? new ProcessRequest(CommandLine.Shell, CommandLine.ScriptArguments(file, arguments), timeout, CurrentPath)
            : new ProcessRequest(file, arguments, timeout, CurrentPath);
    }

    /// <summary>
    /// Programme et arguments d'une commande propre à un outil : programme cherché tel quel s'il est rooté, sinon
    /// dans le PATH, sinon le programme de l'outil trouvé à la détection s'il porte le même nom. Null si introuvable.
    /// </summary>
    public (string File, string Arguments)? ResolveCommand(string? command, string? toolExecutable)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        var (program, arguments) = SplitCommand(command);
        var file = Find(program);
        if (file is null && toolExecutable is not null
            && string.Equals(Path.GetFileNameWithoutExtension(toolExecutable), Path.GetFileNameWithoutExtension(program), StringComparison.OrdinalIgnoreCase))
            file = toolExecutable;
        return file is null ? null : (file, arguments);
    }

    /// <summary>Sépare une commande en programme et arguments ; le programme peut être entre guillemets.</summary>
    public static (string Program, string Arguments) SplitCommand(string command)
    {
        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end > 0)
                return (text[1..end], text[(end + 1)..].Trim());
        }
        var space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
    }
}
