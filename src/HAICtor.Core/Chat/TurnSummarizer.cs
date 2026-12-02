using HAICtor.Core.Compaction;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Chat;

/// <summary>
/// Résumé "Fait / Reste" de fin de tour, pour le tableau de bord : un Claude Code invisible reprend la session sous un
/// autre identifiant, comme la question rapide (--fork-session, sans outils, sans rien enregistrer), avec le modèle
/// choisi dans les paramètres. Un nouveau tour abandonne le calcul précédent de la même session. Échec, délai dépassé
/// ou réponse illisible : pas de résumé, aucun message.
/// </summary>
public sealed class TurnSummarizer(IBackgroundClaude claude, Func<string> model)
{
    /// <summary>Délai maximal d'un résumé.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    public const string Prompt =
        "<system-reminder>Summarize the last turn of this conversation for a dashboard, in the language the user writes in. " +
        "Answer with exactly two lines and nothing else, without tools: \"DONE: \" followed by what this turn did, then " +
        "\"LEFT: \" followed by what remains to do or what you are waiting for from the user. At most 15 words per line." +
        "</system-reminder>";

    /// <summary>Choix du réglage : aucun résumé, puis les modèles de la barre de session sauf "modèle par défaut".</summary>
    public static IReadOnlyList<SessionChoice<string>> ModelChoices { get; } =
        [new("", "None (no summary)"), .. SessionCommands.Models.Where(choice => choice.Value.Length > 0)];

    private readonly Dictionary<Guid, CancellationTokenSource> _running = [];

    /// <summary>Calcule le résumé du tour qui vient de finir ; <paramref name="done"/> n'est appelé qu'avec un résumé lisible.</summary>
    public async Task SummarizeAsync(Guid sessionId, CompactionSource source, Action<TurnSummary> done)
    {
        Cancel(sessionId);
        if (model() is not { Length: > 0 } name)
            return;
        var cancel = new CancellationTokenSource();
        _running[sessionId] = cancel;
        try
        {
            var result = await claude.RunAsync(BackgroundClaudeRequest.Fork(source, name, Prompt, RunTimeout), cancel.Token);
            if (!cancel.IsCancellationRequested && result.ExitCode == 0 && Parse(result.Output) is { } summary)
                done(summary);
        }
        catch (OperationCanceledException)
        {
            // Nouveau tour ou session fermée : ce résumé ne sert plus.
        }
        finally
        {
            if (_running.TryGetValue(sessionId, out var current) && current == cancel)
                _running.Remove(sessionId);
            cancel.Dispose();
        }
    }

    /// <summary>Abandonne le calcul en cours de la session.</summary>
    public void Cancel(Guid sessionId)
    {
        if (_running.Remove(sessionId, out var cancel))
            cancel.Cancel();
    }

    /// <summary>Lignes "DONE:" et "LEFT:" de la réponse (gras Markdown toléré) ; null s'il en manque une.</summary>
    public static TurnSummary? Parse(string output)
    {
        string? done = null, left = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim().Trim('*', '-', ' ').Replace("**", "");
            if (Value(line, "DONE:") is { } d)
                done ??= d;
            else if (Value(line, "LEFT:") is { } l)
                left ??= l;
        }
        return done is not null && left is not null ? new TurnSummary(done, left) : null;
    }

    private static string? Value(string line, string label) =>
        line.StartsWith(label, StringComparison.OrdinalIgnoreCase) && line[label.Length..].Trim() is { Length: > 0 } value ? value : null;
}
