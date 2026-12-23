using System.Text.Json;
using System.Text.RegularExpressions;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sync;

namespace HAICtor.Core.Accounts;

/// <summary>Échec de la connexion de Claude Code, avec son message.</summary>
public sealed class ClaudeAuthException(string message) : Exception(message);

/// <summary>
/// État de la connexion de Claude Code : compte (e-mail), forfait et mode de connexion ("claude.ai", clé API...), null
/// s'ils ne sont pas donnés.
/// </summary>
public sealed record ClaudeStatus(bool LoggedIn, string? Email = null, string? Plan = null, string? AuthMethod = null)
{
    /// <summary>Mode de connexion d'un compte Claude.ai, le seul qui permet la dictée.</summary>
    public const string ClaudeAiMethod = "claude.ai";

    /// <summary>La dictée de Claude Code est permise (compte Claude.ai) ; null si le mode de connexion n'est pas connu.</summary>
    public bool? AllowsDictation => LoggedIn && AuthMethod is { } method ? method == ClaudeAiMethod : null;
}

/// <summary>Connexion du Claude Code installé à son compte. Remplacé par un faux dans les tests.</summary>
public interface IClaudeAuth
{
    /// <summary>Claude Code est installé.</summary>
    bool IsAvailable { get; }

    /// <summary>État de la connexion de Claude Code ; null si l'état n'a pas pu être lu.</summary>
    Task<ClaudeStatus?> GetStatusAsync(CancellationToken cancellation = default);

    /// <summary>
    /// Connexion par l'abonnement Claude, dans le navigateur : <paramref name="onUrl"/> reçoit l'adresse de la page de
    /// connexion quand Claude Code l'affiche. Se termine une fois la connexion faite.
    /// </summary>
    Task LoginAsync(Action<string> onUrl, CancellationToken cancellation = default);

    /// <summary>Déconnexion du compte : Claude Code oublie ses identifiants.</summary>
    Task LogoutAsync(CancellationToken cancellation = default);
}

/// <summary>
/// Claude Code lancé sans fenêtre : "claude auth status --json" pour l'état, "claude auth login --claudeai" pour la
/// connexion, "claude auth logout" pour la déconnexion. Claude Code garde lui-même ses identifiants, HAICtor ne les lit jamais.
/// </summary>
/// <param name="variables">Variables d'environnement de la session (ex. CLAUDE_CONFIG_DIR), null pour celles de HAICtor.</param>
public sealed partial class ClaudeAuth(IProcessRunner runner, string? claude, string? pathVariable = null,
    IReadOnlyDictionary<string, string>? variables = null) : IClaudeAuth
{
    private static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(15);

    public bool IsAvailable => claude is not null;

    public async Task<ClaudeStatus?> GetStatusAsync(CancellationToken cancellation = default)
    {
        var result = await RunAsync(["auth", "status", "--json"], StatusTimeout, null, cancellation).ConfigureAwait(false);
        return ParseStatus(result.Output);
    }

    public async Task LoginAsync(Action<string> onUrl, CancellationToken cancellation = default)
    {
        var sent = false;
        void OnLine(string line)
        {
            var match = UrlPattern().Match(line);
            if (sent || !match.Success)
                return;
            sent = true;
            onUrl(match.Value);
        }

        var result = await RunAsync(["auth", "login", "--claudeai"], LoginTimeout, OnLine, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        Check(result);
    }

    public async Task LogoutAsync(CancellationToken cancellation = default) =>
        Check(await RunAsync(["auth", "logout"], StatusTimeout, null, cancellation).ConfigureAwait(false));

    private static void Check(ProcessResult result)
    {
        if (!result.Succeeded)
            throw new ClaudeAuthException(result.Output.Trim().Length > 0
                ? result.Output.Trim()
                : $"claude: {result.ExitCode?.ToString() ?? "timeout"}");
    }

    /// <summary>
    /// État lu dans la sortie JSON de "claude auth status" : "loggedIn", "email", le forfait ("planTier", à défaut
    /// "subscriptionType") et le mode de connexion ("authMethod"). Null sans "loggedIn".
    /// </summary>
    public static ClaudeStatus? ParseStatus(string output)
    {
        var start = output.IndexOf('{');
        var end = output.LastIndexOf('}');
        if (start < 0 || end < start)
            return null;
        try
        {
            using var document = JsonDocument.Parse(output.AsMemory(start, end - start + 1));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("loggedIn", out var loggedIn)
                || loggedIn.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return null;
            return new ClaudeStatus(loggedIn.GetBoolean(), Text(root, "email"),
                PlanName(Text(root, "planTier") ?? Text(root, "subscriptionType")), Text(root, "authMethod"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                                                 && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    /// <summary>Forfait lisible : "max_5x" devient "Max 5x", "pro" devient "Pro".</summary>
    private static string? PlanName(string? plan) =>
        plan is null
            ? null
            : string.Join(' ', plan.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Select((word, index) => index == 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word));

    private Task<ProcessResult> RunAsync(IEnumerable<string> arguments, TimeSpan timeout, Action<string>? onLine, CancellationToken cancellation)
    {
        if (claude is null)
            throw new ClaudeAuthException("Claude Code is not installed.");
        var request = new ProcessRequest(claude, CommandLine.Join(arguments), timeout, pathVariable, IncludeErrors: true, variables);
        return runner.RunAsync(request, onLine, cancellation);
    }

    // Adresse de connexion affichée par Claude Code si le navigateur ne s'ouvre pas.
    [GeneratedRegex(@"https://\S+")]
    private static partial Regex UrlPattern();
}
