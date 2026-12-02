using System.Globalization;
using System.Text.RegularExpressions;

namespace HAICtor.Core.Prerequisites;

/// <summary>
/// Avancement d'une série d'installations : part faite de l'élément en cours, lue dans les lignes de progression de
/// winget (pourcentage, ou octets reçus / total), et texte ajouté au titre de la fenêtre.
/// </summary>
public static partial class InstallProgress
{
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*%")]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*([KMGT]?i?B|[KMGT]?o)\s*/\s*(\d+(?:[.,]\d+)?)\s*([KMGT]?i?B|[KMGT]?o)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex BytesPattern();

    /// <summary>Part faite (0 à 1) d'une ligne de progression de winget, null si elle n'en indique pas.</summary>
    public static double? ParseFraction(string line)
    {
        if (BytesPattern().Match(line) is { Success: true } bytes)
        {
            var total = Bytes(bytes.Groups[3].Value, bytes.Groups[4].Value);
            return total > 0 ? Math.Clamp(Bytes(bytes.Groups[1].Value, bytes.Groups[2].Value) / total, 0, 1) : null;
        }
        if (PercentPattern().Match(line) is { Success: true } percent)
            return Math.Clamp(Number(percent.Groups[1].Value) / 100, 0, 1);
        return null;
    }

    /// <summary>
    /// Texte ajouté au titre : pourcentage global ("42 %") quand la part de l'élément en cours est connue, sinon
    /// rang de l'élément en cours ("2/4"). <paramref name="done"/> éléments terminés sur <paramref name="total"/>.
    /// </summary>
    public static string TitleSuffix(int done, int total, double? currentFraction)
    {
        if (currentFraction is not { } fraction)
            return $"{Math.Min(done + 1, total)}/{total}";
        var percent = (int)Math.Floor((done + fraction) * 100 / total);
        return $"{Math.Clamp(percent, 0, 100)} %";
    }

    private static double Bytes(string number, string unit) =>
        Number(number) * char.ToUpperInvariant(unit[0]) switch
        {
            'K' => 1024d,
            'M' => 1024d * 1024,
            'G' => 1024d * 1024 * 1024,
            'T' => 1024d * 1024 * 1024 * 1024,
            _ => 1d,
        };

    private static double Number(string text) =>
        double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
}
