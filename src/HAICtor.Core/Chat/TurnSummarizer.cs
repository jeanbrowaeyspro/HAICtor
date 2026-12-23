using System.Globalization;
using HAICtor.Core.Compaction;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Notifications;
using HAICtor.Core.Sessions;

namespace HAICtor.Core.Chat;

/// <summary>
/// Résumé "Fait / Reste" de fin de tour, pour le tableau de bord : un Claude Code invisible reprend la session sous un
/// autre identifiant, comme la question rapide (--fork-session, sans outils, sans rien enregistrer), avec le modèle
/// choisi dans les paramètres. Pour une question ou une autorisation, le même appel donne la phrase de l'annonce
/// vocale, et selon les réglages le niveau de risque de l'autorisation ou la réponse suggérée. Un nouveau tour
/// abandonne le calcul précédent de la même session. Échec, délai dépassé ou réponse illisible : pas de résumé, aucun
/// message.
/// </summary>
/// <param name="risk">Réglage "Niveau de risque des autorisations", relu à chaque résumé.</param>
/// <param name="suggest">Réglage "Réponse suggérée", relu à chaque résumé.</param>
public sealed class TurnSummarizer(IBackgroundClaude claude, Func<string> model, Func<bool>? risk = null, Func<bool>? suggest = null)
{
    /// <summary>Délai maximal d'un résumé.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    private const string Summary =
        "Summarize the last turn of this conversation for a dashboard, in the language the user writes in. " +
        "Answer without tools, with only the lines below and nothing else: \"DONE: \" followed by what this turn did, then " +
        "\"LEFT: \" followed by what remains to do or what you are waiting for from the user. At most 15 words per line.";

    private const string SayLine =
        " Then \"SAY: \" followed by one sentence in {0} of at most 20 words, written to be read aloud, telling what you " +
        "are waiting for from the user. Start with a verb in the third person, without a subject: the speaker adds the " +
        "session name before it. For a permission, say what you want to do in plain words (e.g. \"wants to run a script " +
        "that deletes the build folder\"); for a question, give the question (e.g. \"asks which date format to keep\"). " +
        "No full path, no code, no Markdown.";

    private const string RiskLine =
        " Then \"RISK: \" followed by one word for the permission you are waiting for: \"read\" (read-only: reading, " +
        "searching, listing, viewing a page), \"write\" (creating or modifying files, a command that changes something) " +
        "or \"delete\" (deleting, overwriting, rewriting git history, sending outside: push, mail, publishing).";

    private const string SuggestLine =
        " Then \"SUGGEST: \" followed by the answer you would recommend to your question: the label of the option " +
        "exactly as written, or for an open question a short answer of at most 15 words.";

    /// <summary>Consigne du résumé selon ce qu'attend la session et les réglages du risque et de la suggestion.</summary>
    public static string PromptFor(WaitReason reason, bool risk, bool suggest)
    {
        var prompt = Summary;
        if (reason != WaitReason.Finished)
            prompt += string.Format(CultureInfo.InvariantCulture, SayLine, Localizer.Instance.IsFrench ? "French" : "English");
        if (reason == WaitReason.Permission && risk)
            prompt += RiskLine;
        if (reason == WaitReason.Question && suggest)
            prompt += SuggestLine;
        return "<system-reminder>" + prompt + "</system-reminder>";
    }

    /// <summary>Choix du réglage : aucun résumé, puis les modèles de la barre de session sauf "modèle par défaut".</summary>
    public static IReadOnlyList<SessionChoice<string>> ModelChoices =>
        [new("", "None (no summary)"), .. SessionCommands.Models.Where(choice => choice.Value.Length > 0)];

    private readonly Dictionary<Guid, CancellationTokenSource> _running = [];

    /// <summary>Calcule le résumé du tour qui vient de finir ; <paramref name="done"/> n'est appelé qu'avec un résumé lisible.</summary>
    /// <param name="reason">Ce qu'attend la session à la fin du tour : réponse finie, question ou autorisation.</param>
    public Task SummarizeAsync(Guid sessionId, CompactionSource source, WaitReason reason, Action<TurnSummary> done) =>
        SummarizeAsync(sessionId, reason, async (name, prompt, cancellation) =>
        {
            var result = await claude.RunAsync(BackgroundClaudeRequest.Fork(source, name, prompt, RunTimeout), cancellation);
            return result.ExitCode == 0 ? result.Output : null;
        }, done);

    /// <summary>Même calcul, la demande étant posée à l'agent de la session par <paramref name="ask"/>.</summary>
    /// <param name="ask">Réponse au modèle réglé et à la consigne donnés, null sur un échec ; abandonnée par son jeton.</param>
    public async Task SummarizeAsync(Guid sessionId, WaitReason reason, Func<string, string, CancellationToken, Task<string?>> ask,
        Action<TurnSummary> done)
    {
        Cancel(sessionId);
        if (model() is not { Length: > 0 } name)
            return;
        var cancel = new CancellationTokenSource();
        _running[sessionId] = cancel;
        try
        {
            var output = await ask(name, PromptFor(reason, risk?.Invoke() == true, suggest?.Invoke() == true), cancel.Token);
            if (!cancel.IsCancellationRequested && output is not null && Parse(output) is { } summary)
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

    /// <summary>
    /// Lignes "DONE:" et "LEFT:" de la réponse (gras Markdown toléré), null s'il en manque une, et lignes facultatives
    /// "SAY:", "RISK:" et "SUGGEST:".
    /// </summary>
    public static TurnSummary? Parse(string output)
    {
        string? done = null, left = null, say = null, risk = null, suggestion = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim().Trim('*', '-', ' ').Replace("**", "");
            if (Value(line, "DONE:") is { } d)
                done ??= d;
            else if (Value(line, "LEFT:") is { } l)
                left ??= l;
            else if (Value(line, "SAY:") is { } s)
                say ??= s;
            else if (Value(line, "RISK:") is { } r)
                risk ??= r;
            else if (Value(line, "SUGGEST:") is { } g)
                suggestion ??= g;
        }
        if (done is null || left is null)
            return null;
        return new TurnSummary(done, left) { Say = say?.Trim('"'), Risk = ParseRisk(risk), Suggestion = suggestion?.Trim('"') };
    }

    private static PermissionRisk? ParseRisk(string? word) => word?.Trim('"', '.', ' ').ToLowerInvariant() switch
    {
        "read" => PermissionRisk.Read,
        "write" => PermissionRisk.Write,
        "delete" => PermissionRisk.Delete,
        _ => null,
    };

    private static string? Value(string line, string label) =>
        line.StartsWith(label, StringComparison.OrdinalIgnoreCase) && line[label.Length..].Trim() is { Length: > 0 } value ? value : null;
}
