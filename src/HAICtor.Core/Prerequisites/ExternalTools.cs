namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Lancement et recherche des programmes externes (gh, git, claude) : un exécuteur et un localisateur de PATH
/// uniques, créés une fois pour toute l'application. La recherche se refait à chaque appel : un outil installé
/// pendant que HAICtor tourne est trouvé sans redémarrer.
/// </summary>
/// <param name="addToPath">
/// Ajoute un dossier au PATH des programmes lancés par HAICtor ; par défaut <see cref="AddToProcessPath"/>.
/// </param>
public sealed class ExternalTools(IProcessRunner runner, ExecutableLocator locator, Action<string>? addToPath = null)
{
    private readonly Action<string> _addToPath = addToPath ?? AddToProcessPath;

    public static ExternalTools Shared { get; } = new(new ProcessRunner(), ExecutableLocator.FromRegistry());

    public IProcessRunner Runner { get; } = runner;

    public ExecutableLocator Locator { get; } = locator;

    /// <summary>PATH transmis aux programmes lancés.</summary>
    public string PathVariable => Locator.CurrentPath;

    /// <summary>GitHub CLI, null s'il n'est pas installé.</summary>
    public string? GitHubCli => Locator.Find("gh");

    /// <summary>git, null s'il n'est pas installé.</summary>
    public string? Git => Locator.Find("git");

    /// <summary>
    /// Emplacements d'installation de Claude Code essayés quand il n'est pas dans le PATH (l'installeur natif
    /// ne l'y ajoute pas toujours).
    /// </summary>
    private static readonly string[] ClaudeLocations =
    [
        @"%USERPROFILE%\.local\bin\claude.exe",
        @"%APPDATA%\npm\claude.cmd",
    ];

    /// <summary>
    /// Claude Code (PATH, puis emplacements connus), null s'il n'est pas installé. Trouvé hors du PATH, son dossier
    /// est ajouté au PATH des programmes lancés par HAICtor (sessions, terminal, hooks qui appellent claude), sans
    /// modifier celui du poste.
    /// </summary>
    public string? Claude
    {
        get
        {
            if (Locator.Find("claude") is { } inPath)
                return inPath;
            var installed = ClaudeLocations.Select(Locator.Find).OfType<string>().FirstOrDefault();
            if (installed is not null)
                _addToPath(Path.GetDirectoryName(installed)!);
            return installed;
        }
    }

    /// <summary>
    /// Agent ACP de Mistral Vibe (PATH, puis dossier où l'installe uv tool), null si Vibe n'est pas installé. Le
    /// PATH n'est pas modifié : HAICtor le lance par son chemin complet.
    /// </summary>
    public string? VibeAcp => Locator.Find("vibe-acp") ?? Locator.Find(@"%USERPROFILE%\.local\bin\vibe-acp.exe");

    /// <summary>Interface texte de Mistral Vibe (vibe.exe), installée à côté de vibe-acp ; null sans Vibe.</summary>
    public string? Vibe => VibeAcp is { } acp ? Path.Combine(Path.GetDirectoryName(acp)!, "vibe.exe") : null;

    /// <summary>Dossier où "npm install -g @openai/codex" met l'exécutable natif, sous celui de codex.cmd.</summary>
    private const string CodexNative =
        @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe";

    /// <summary>
    /// Codex (PATH, puis dossier de npm), null s'il n'est pas installé. L'exécutable natif installé par npm est préféré à
    /// codex.cmd, qui le lance par cmd et node.
    /// </summary>
    public string? Codex
    {
        get
        {
            if ((Locator.Find("codex") ?? Locator.Find(@"%APPDATA%\npm\codex.cmd")) is not { } found)
                return null;
            var native = Path.Combine(Path.GetDirectoryName(found)!, CodexNative);
            return File.Exists(native) ? native : found;
        }
    }

    /// <summary>
    /// Ajoute le dossier à la fin du PATH du processus HAICtor, s'il n'y est pas : hérité par tous les programmes
    /// lancés ensuite et relu par <see cref="ExecutableLocator.RegistryPath"/>. Rien n'est écrit dans le registre.
    /// </summary>
    public static void AddToProcessPath(string directory)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var present = path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(entry => string.Equals(entry.TrimEnd('\\'), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (!present)
            Environment.SetEnvironmentVariable("PATH", path.Length == 0 ? directory : $"{path.TrimEnd(';')};{directory}");
    }
}
