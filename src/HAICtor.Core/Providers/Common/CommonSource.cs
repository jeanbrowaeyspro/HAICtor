namespace HAICtor.Core.Providers.Common;

/// <summary>
/// Source commune des consignes de tous les agents : HAICtor.md, règles par domaine et script de début de session, dans
/// %USERPROFILE%\.haictor. Les agents la lisent directement, HAICtor ouvert ou fermé.
/// </summary>
public sealed class CommonSource(string directory, string userProfile)
{
    public const string InstructionsName = "HAICtor.md";

    public const string RulesName = "rules";

    /// <summary>Source de l'utilisateur de ce poste.</summary>
    public static CommonSource ForProfile(string userProfile) => new(Path.Combine(userProfile, ".haictor"), userProfile);

    public string Directory { get; } = directory;

    public string InstructionsFile => Path.Combine(Directory, InstructionsName);

    public string RulesDirectory => Path.Combine(Directory, RulesName);

    /// <summary>Script appelé par les hooks de Codex et de Vibe : écrit par HAICtor, hors de la synchronisation.</summary>
    public string ScriptFile => Path.Combine(Directory, "hooks", "context.ps1");

    public bool Exists => File.Exists(InstructionsFile);

    /// <summary>Règles de la source, sous-dossiers compris, dans un ordre stable d'un poste à l'autre.</summary>
    public IReadOnlyList<string> Rules() => System.IO.Directory.Exists(RulesDirectory)
        ? System.IO.Directory.EnumerateFiles(RulesDirectory, "*.md", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList()
        : [];

    /// <summary>
    /// Chemin écrit dans le fichier d'un agent : barres obliques, "~/" pour le profil, donc identique sur tous les postes.
    /// </summary>
    public string Portable(string path) => IsUnderProfile(path)
        ? "~/" + Path.GetRelativePath(userProfile, path).Replace('\\', '/')
        : path.Replace('\\', '/');

    private bool IsUnderProfile(string path) =>
        path.StartsWith(userProfile.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>Script de cette version de HAICtor.</summary>
    public static string ScriptContent()
    {
        using var stream = typeof(CommonSource).Assembly.GetManifestResourceStream("HAICtor.context.ps1")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Écrit le script s'il manque ou vient d'une autre version de HAICtor.</summary>
    public void WriteScript()
    {
        var content = ScriptContent();
        if (File.Exists(ScriptFile) && File.ReadAllText(ScriptFile) == content)
            return;
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(ScriptFile)!);
        File.WriteAllText(ScriptFile, content);
    }
}
