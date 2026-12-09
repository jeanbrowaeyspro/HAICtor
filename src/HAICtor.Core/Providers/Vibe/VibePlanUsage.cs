using System.Globalization;
using System.Text.RegularExpressions;

namespace HAICtor.Core.Providers.Vibe;

/// <summary>
/// Consommation de l'offre Mistral, lue dans la réponse de la commande /usage de Vibe ("Vibe plan: 12% used, resets
/// on 1 Jan 2027."). Aucune méthode ACP ne la donne : si le texte change de forme, <see cref="TryParse"/> rend null
/// et la jauge reste inconnue.
/// </summary>
public sealed partial record VibePlanUsage(double Percent, DateOnly? ResetsOn)
{
    /// <summary>Commande envoyée à Vibe : réponse immédiate, sans appel au modèle ni trace dans l'historique.</summary>
    public const string Command = "/usage";

    public static VibePlanUsage? TryParse(string? text)
    {
        if (text is null || UsageLine().Match(text) is not { Success: true } match
            || !double.TryParse(match.Groups["percent"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
            return null;
        DateOnly? reset = DateOnly.TryParseExact(match.Groups["reset"].Value.Trim(), ["d MMM yyyy", "d MMMM yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
        return new VibePlanUsage(percent, reset);
    }

    [GeneratedRegex(@"plan:\s*(?<percent>\d+(?:\.\d+)?)\s*%\s*used(?:,\s*resets\s+on\s+(?<reset>[^.\n]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex UsageLine();
}
