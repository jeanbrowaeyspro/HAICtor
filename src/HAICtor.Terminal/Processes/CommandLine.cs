using Shared = HAICtor.Core.Sync.CommandLine;

namespace HAICtor.Terminal.Processes;

/// <summary>
/// Construction de la ligne de commande Windows passée à CreateProcess, protégée par celle du cœur.
/// </summary>
public static class CommandLine
{
    /// <summary>
    /// Cherche l'exécutable dans le PATH donné, en essayant les extensions de PATHEXT.
    /// Retourne le nom d'origine s'il n'est pas trouvé (CreateProcess signalera l'erreur).
    /// </summary>
    public static string Resolve(string fileName, IReadOnlyDictionary<string, string> environment)
    {
        if (Path.IsPathRooted(fileName) && File.Exists(fileName))
        {
            return fileName;
        }

        var extensions = (environment.TryGetValue("PATHEXT", out var pathExt) ? pathExt : ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> candidates = Path.HasExtension(fileName)
            ? [fileName]
            : extensions.Select(extension => fileName + extension.ToLowerInvariant());

        IEnumerable<string> directories = Path.IsPathRooted(fileName) || fileName.Contains(Path.DirectorySeparatorChar)
            ? [string.Empty]
            : (environment.TryGetValue("PATH", out var path) ? path : string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(directory => directory.Trim('"'));

        foreach (var directory in directories)
        {
            foreach (var candidate in candidates)
            {
                var full = Path.Combine(directory, candidate);
                if (File.Exists(full))
                {
                    return Path.GetFullPath(full);
                }
            }
        }

        return fileName;
    }

    /// <summary>
    /// Ligne de commande complète, prête pour CreateProcess : un script .cmd ou .bat passe par l'interpréteur de commandes.
    /// </summary>
    public static string Build(TerminalLaunchSpec spec, IReadOnlyDictionary<string, string> environment)
    {
        var executable = Resolve(spec.FileName, environment);
        if (!Shared.IsScript(executable))
        {
            return Shared.Join(spec.Arguments.Prepend(executable));
        }

        var shell = environment.TryGetValue("ComSpec", out var comSpec) ? comSpec : "cmd.exe";
        return $"{Shared.Quote(shell)} {Shared.ScriptArguments(executable, spec.Arguments)}";
    }
}
