using System.Text.RegularExpressions;

namespace HAICtor.Core.Storage;

/// <summary>
/// Chemins de projets partagés entre postes par la synchronisation, dont le profil Windows diffère
/// (C:\Users\jeanb sur l'un, C:\Users\JeanBrowaeys sur l'autre). Envoyés avec %USERPROFILE% à la place du profil,
/// ramenés au profil du poste à la réception et au chargement.
/// </summary>
public static partial class ProfilePaths
{
    public const string Token = "%USERPROFILE%";

    /// <summary>Chemin sous le profil écrit avec <see cref="Token"/>, les autres inchangés.</summary>
    public static string Neutral(string path, string profile)
    {
        var root = profile.TrimEnd('\\');
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase))
            return Token;
        return path.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase) ? Token + path[root.Length..] : path;
    }

    /// <summary>
    /// Chemin pour ce poste : <see cref="Token"/> remplacé par le profil, et chemin sous le profil d'un autre poste
    /// (X:\Users\autre\...) ramené sous celui-ci s'il n'existe pas ici.
    /// </summary>
    public static string Local(string path, string profile, Func<string, bool> exists)
    {
        var root = profile.TrimEnd('\\');
        if (path.Equals(Token, StringComparison.OrdinalIgnoreCase))
            return root;
        if (path.StartsWith(Token + '\\', StringComparison.OrdinalIgnoreCase))
            return root + path[Token.Length..];
        if (OtherProfile().Match(path) is { Success: true } match
            && OtherProfile().Match(root + '\\') is { Success: true } own
            && !match.Groups["profile"].Value.Equals(own.Groups["profile"].Value, StringComparison.OrdinalIgnoreCase)
            && !exists(path))
            return root + match.Groups["rest"].Value;
        return path;
    }

    [GeneratedRegex(@"^(?<profile>[A-Za-z]:\\Users\\[^\\]+)(?<rest>\\.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex OtherProfile();
}
