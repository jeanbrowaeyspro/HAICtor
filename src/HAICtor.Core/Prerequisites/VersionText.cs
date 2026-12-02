using System.Text.RegularExpressions;

namespace HAICtor.Core.Prerequisites;

/// <summary>Numéros de version lus dans la sortie des outils et comparés entre eux.</summary>
public static partial class VersionText
{
    /// <summary>Premier numéro de version (au moins deux nombres séparés par des points) d'une sortie.</summary>
    public static string? Parse(string output) =>
        VersionPattern().Match(output) is { Success: true } match ? match.Value : null;

    /// <summary>
    /// Compare deux versions nombre par nombre, sur les nombres présents dans les deux : "2.56.0"
    /// (git --version) et "2.56.0.4" (paquet winget) sont considérées égales.
    /// </summary>
    public static int Compare(string first, string second)
    {
        var a = Numbers(first);
        var b = Numbers(second);
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            if (a[i] != b[i])
                return a[i].CompareTo(b[i]);
        }
        return 0;
    }

    private static List<long> Numbers(string version) =>
        Parse(version) is { } text ? text.Split('.').Select(long.Parse).ToList() : [];

    [GeneratedRegex(@"(?<![\d.])\d{1,9}(?:\.\d{1,9}){1,3}")]
    private static partial Regex VersionPattern();
}
