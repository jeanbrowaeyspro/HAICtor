using System.Text.Json;
using HAICtor.Core.Compaction;

namespace HAICtor.Tests;

/// <summary>Faux Claude Code invisible : garde les demandes et répond par la fonction donnée (le vrai n'est jamais lancé).</summary>
internal sealed class FakeBackgroundClaude(Func<BackgroundClaudeRequest, CancellationToken, Task<BackgroundClaudeResult>> answer)
    : IBackgroundClaude
{
    public static readonly BackgroundClaudeResult Failure = new(1, "", "boom\nsuite");

    /// <summary>Échoue toujours : pour les tests qui ne compactent pas.</summary>
    public FakeBackgroundClaude() : this((_, _) => Task.FromResult(Failure))
    {
    }

    public List<BackgroundClaudeRequest> Requests { get; } = [];

    public Task<BackgroundClaudeResult> RunAsync(BackgroundClaudeRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return answer(request, cancellationToken);
    }

    /// <summary>Identifiant de la copie reprise par la demande (--resume).</summary>
    public static string CopyId(BackgroundClaudeRequest request) => request.Arguments[request.Arguments.ToList().IndexOf("--resume") + 1];

    /// <summary>Ligne de résumé que /compact écrit dans le fichier de la session.</summary>
    public static string SummaryLine(string text) =>
        JsonSerializer.Serialize(new { type = "user", isCompactSummary = true, message = new { role = "user", content = text } });
}
