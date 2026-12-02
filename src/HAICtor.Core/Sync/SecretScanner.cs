using System.Text;
using System.Text.RegularExpressions;
using HAICtor.Core.Storage;

namespace HAICtor.Core.Sync;

/// <summary>
/// Contrôle des secrets avant tout envoi vers le dépôt : un fichier dont le nom ou le contenu ressemble à un
/// identifiant, un jeton ou une clé n'est jamais synchronisé, il est exclu et signalé.
/// </summary>
public static partial class SecretScanner
{
    private static readonly string[] SecretFileNames =
    [
        ".credentials.json", ".netrc", "_netrc", ".git-credentials", ".npmrc", ".pypirc",
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519",
    ];

    private static readonly string[] SecretExtensions = [".pem", ".key", ".pfx", ".p12", ".ppk", ".keystore", ".jks"];

    /// <summary>Nom de fichier propre aux identifiants (.credentials.json, .env, clés privées...).</summary>
    public static bool IsSecretFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return SecretFileNames.Contains(name, StringComparer.OrdinalIgnoreCase)
            || name.Equals(".env", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
            || SecretExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Texte qui contient un motif de jeton ou de clé.</summary>
    public static bool ContainsSecret(string text) => SecretPattern().IsMatch(text);

    /// <summary>Fichier à exclure : nom d'identifiants, ou contenu texte qui contient un jeton ou une clé.</summary>
    public static bool IsSecret(string fileName, byte[] content) =>
        IsSecretFileName(fileName) || !FileContent.IsBinary(content) && ContainsSecret(Encoding.UTF8.GetString(content));

    // Jetons GitHub, clés Anthropic / OpenAI, AWS, Google, Slack, GitLab, clés privées, puis toute affectation d'une
    // valeur longue (lettres et chiffres mêlés) à un nom de clé, de jeton, de secret ou de mot de passe.
    [GeneratedRegex("""
        \b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|sk-ant-[A-Za-z0-9_\-]{20,}|sk-(?:proj-)?[A-Za-z0-9_\-]{32,}
        |AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_\-]{35}|xox[abposr]-[A-Za-z0-9\-]{10,}|glpat-[A-Za-z0-9_\-]{20,})
        |-----BEGIN\ [A-Z ]*PRIVATE\ KEY-----
        |(?i:[A-Za-z0-9_\-]*(?:api[_\-]?key|secret|token|password|passwd)[A-Za-z0-9_\-]*)["']?\s*[:=]\s*["']
         (?=[^"'\s]*[0-9])(?=[^"'\s]*[A-Za-z])[^"'\s$<>{}]{16,}["']
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex SecretPattern();
}
