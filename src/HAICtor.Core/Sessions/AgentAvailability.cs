using System.Collections.Concurrent;
using HAICtor.Core.Model;

namespace HAICtor.Core.Sessions;

/// <summary>
/// Agents utilisables sur ce poste (installés, compte non déconnecté) : HAICtor s'utilise avec un seul des trois. Une nouvelle
/// session prévue pour un agent inutilisable part chez un autre.
/// </summary>
public static class AgentAvailability
{
    /// <summary>Dernier état lu de chaque compte ; absent tant qu'il n'est pas connu.</summary>
    private static readonly ConcurrentDictionary<SessionProvider, bool> Accounts = [];

    /// <summary>Agent installé ; donné par l'application au démarrage.</summary>
    public static Func<SessionProvider, bool> IsInstalled { get; set; } = _ => true;

    /// <summary>État lu du compte d'un agent, null s'il n'a pas pu être lu.</summary>
    public static void SetConnected(SessionProvider provider, bool? connected)
    {
        if (connected is { } known)
            Accounts[provider] = known;
        else
            Accounts.TryRemove(provider, out _);
    }

    /// <summary>
    /// Agent à prendre à la place de <paramref name="provider"/> : null s'il est utilisable (un compte pas encore lu est
    /// supposé connecté) ou si aucun autre ne l'est. Un compte vu connecté passe avant un compte pas encore lu.
    /// </summary>
    /// <param name="variables">Variables de l'environnement : elles peuvent donner à Claude Code un autre compte que celui lu.</param>
    public static SessionProvider? ReplacementFor(SessionProvider provider, IReadOnlyDictionary<string, string>? variables = null)
    {
        if (IsUsable(provider))
            return null;
        return Enum.GetValues<SessionProvider>()
            .Where(other => other != provider && IsUsable(other))
            .OrderByDescending(other => Accounts.GetValueOrDefault(other))
            .Select(other => (SessionProvider?)other)
            .FirstOrDefault();

        bool IsUsable(SessionProvider candidate) => IsInstalled(candidate)
            && (Accounts.GetValueOrDefault(candidate, true) || candidate == SessionProvider.Claude && HasOwnClaudeAccount(variables));
    }

    /// <summary>Variables qui changent le compte de Claude Code (dossier de configuration, clé API, fournisseur d'accès).</summary>
    public static bool HasOwnClaudeAccount(IReadOnlyDictionary<string, string>? variables) =>
        variables?.Keys.Any(name => name.StartsWith("CLAUDE_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)) == true;
}
