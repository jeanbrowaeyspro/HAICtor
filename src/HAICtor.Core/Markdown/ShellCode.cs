namespace HAICtor.Core.Markdown;

/// <summary>
/// Bloc de code du chat exécutable dans le terminal de commandes (onglet "Terminal") : langage de shell ou sans
/// langage, ou commande donnée pour le mode "!" de Claude Code.
/// </summary>
public static class ShellCode
{
    private static readonly HashSet<string> ShellLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "shell", "zsh", "powershell", "ps", "ps1", "pwsh", "cmd", "bat", "batch", "console", "terminal",
    };

    /// <summary>Le bloc reçoit un bouton Exécuter.</summary>
    public static bool IsRunnable(string language, string code) =>
        code.Trim().Length > 0
        && (language.Trim().Length == 0 || ShellLanguages.Contains(language.Trim()) || code.TrimStart().StartsWith('!'));

    /// <summary>Commande à exécuter : le "!" du mode commande de Claude Code est retiré en tête de chaque ligne.</summary>
    public static string Command(string code) =>
        string.Join('\n', code.Trim().Split('\n').Select(line => line.TrimStart() is ['!', .. var rest] ? rest.TrimStart() : line));
}
