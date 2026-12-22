namespace HAICtor.Core.Compaction;

/// <summary>
/// Lancement de Claude Code sans fenêtre : arguments, dossier de travail, variables de la session, délai maximal.
/// <paramref name="Input"/> : texte écrit sur l'entrée standard, où "claude -p" sans argument de demande lit sa
/// demande (un texte libre, sur plusieurs lignes, ne passe pas sans risque par l'interpréteur de commandes).
/// </summary>
public sealed record BackgroundClaudeRequest(
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment,
    TimeSpan Timeout,
    string? Input = null)
{
    /// <summary>
    /// Question posée à une copie de la session (--fork-session, sans outils, rien d'enregistré), réponse en texte brut :
    /// la session d'origine n'est pas touchée.
    /// </summary>
    public static BackgroundClaudeRequest Fork(CompactionSource source, string? model, string input, TimeSpan timeout) =>
        new(["-p", "--resume", source.SessionId.ToString("D"), "--fork-session", "--no-session-persistence", "--tools", "",
            "--output-format", "text", .. ModelArguments(model)], source.WorkingDirectory, source.Environment, timeout, input);

    /// <summary>Question sans session reprise ni outils, rien d'enregistré, réponse en texte brut.</summary>
    public static BackgroundClaudeRequest Ask(string? model, string input, string workingDirectory,
        IReadOnlyDictionary<string, string> environment, TimeSpan timeout) =>
        new(["-p", "--no-session-persistence", "--tools", "", "--output-format", "text", .. ModelArguments(model)],
            workingDirectory, environment, timeout, input);

    /// <summary>Demande faite directement dans la session <paramref name="sessionId"/> (sans la dupliquer), <paramref name="prompt"/> en arguments.</summary>
    public static BackgroundClaudeRequest Resume(CompactionSource source, Guid sessionId, IEnumerable<string> prompt, TimeSpan timeout) =>
        new(["-p", .. prompt, "--resume", sessionId.ToString("D"), .. ModelArguments(source.Model)], source.WorkingDirectory,
            source.Environment, timeout);

    private static string[] ModelArguments(string? model) => string.IsNullOrEmpty(model) ? [] : ["--model", Sessions.ModelCatalog.ClaudeArgument(model)];
}

/// <summary>Fin du lancement : code de sortie, sorties standard et d'erreur, dépassement du délai.</summary>
public sealed record BackgroundClaudeResult(int ExitCode, string Output, string Error, bool TimedOut = false)
{
    /// <summary>Première ligne non vide de la sortie d'erreur, null s'il n'y en a pas.</summary>
    public string? FirstErrorLine => Error.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
}

/// <summary>Claude Code invisible (sans fenêtre ni pseudo-console), remplacé par un faux dans les tests.</summary>
public interface IBackgroundClaude
{
    /// <summary>Lance Claude Code et attend sa fin ; l'annulation arrête tous ses processus.</summary>
    Task<BackgroundClaudeResult> RunAsync(BackgroundClaudeRequest request, CancellationToken cancellationToken);
}
