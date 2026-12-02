using System.Text.RegularExpressions;

namespace HAICtor.Core.Transcripts;

/// <summary>
/// Emplacement du fichier .jsonl qu'écrit Claude Code pour une session :
/// &lt;dossier de config&gt;\projects\&lt;dossier de travail encodé&gt;\&lt;identifiant&gt;.jsonl.
/// </summary>
public static partial class TranscriptLocator
{
    /// <summary>Variable d'environnement qui déplace le dossier de config de Claude Code.</summary>
    public const string ConfigDirectoryVariable = "CLAUDE_CONFIG_DIR";

    /// <summary>
    /// Dossier projects de Claude Code : celui du dossier de config donné par l'environnement de la session,
    /// sinon celui de HAICtor, sinon %USERPROFILE%\.claude.
    /// </summary>
    public static string ProjectsRoot(IReadOnlyDictionary<string, string>? sessionVariables = null) =>
        Path.Combine(ConfigDirectory(sessionVariables), "projects");

    /// <summary>
    /// Dossier de config de Claude Code : celui donné par l'environnement de la session, sinon celui de HAICtor,
    /// sinon %USERPROFILE%\.claude.
    /// </summary>
    public static string ConfigDirectory(IReadOnlyDictionary<string, string>? sessionVariables = null)
    {
        var configDirectory = sessionVariables?.GetValueOrDefault(ConfigDirectoryVariable)
            ?? Environment.GetEnvironmentVariable(ConfigDirectoryVariable);
        return string.IsNullOrWhiteSpace(configDirectory) ? DefaultConfigDirectory : configDirectory;
    }

    /// <summary>%USERPROFILE%.claude, sans tenir compte de l'environnement.</summary>
    public static string DefaultConfigDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    /// <summary>Nom du dossier d'un dossier de travail : tout caractère autre qu'une lettre ASCII ou un chiffre devient '-'.</summary>
    public static string EncodeFolder(string workingDirectory) => NotAlphanumeric().Replace(workingDirectory, "-");

    /// <summary>
    /// Fichier de la session : à l'emplacement attendu, sinon cherché dans les dossiers de projets (un seul niveau,
    /// cas des chemins très longs dont Claude Code raccourcit le nom), sinon l'emplacement attendu.
    /// </summary>
    public static string Locate(string projectsRoot, string workingDirectory, Guid sessionId)
    {
        var fileName = FileName(sessionId);
        var expected = Expected(projectsRoot, workingDirectory, sessionId);
        if (File.Exists(expected) || !Directory.Exists(projectsRoot))
            return expected;
        foreach (var folder in Directory.EnumerateDirectories(projectsRoot))
        {
            var candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate))
                return candidate;
        }
        return expected;
    }

    /// <summary>Emplacement où Claude Code écrit le fichier de la session pour ce dossier de travail.</summary>
    public static string Expected(string projectsRoot, string workingDirectory, Guid sessionId) =>
        Path.Combine(StorageFolder(projectsRoot, workingDirectory), FileName(sessionId));

    /// <summary>Dossier de stockage de Claude Code d'un dossier de travail : historiques, mémoire automatique.</summary>
    public static string StorageFolder(string projectsRoot, string workingDirectory) =>
        Path.Combine(projectsRoot, EncodeFolder(workingDirectory));

    public static string FileName(Guid sessionId) => $"{sessionId:D}.jsonl";

    /// <summary>Dossier &lt;identifiant&gt; rangé à côté du fichier de la session (sous-agents, fichiers joints).</summary>
    public static string SessionFolder(string transcriptFile, Guid sessionId) =>
        Path.Combine(Path.GetDirectoryName(transcriptFile)!, sessionId.ToString("D"));

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NotAlphanumeric();
}
