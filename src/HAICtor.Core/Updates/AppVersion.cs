using System.Globalization;

namespace HAICtor.Core.Updates;

/// <summary>
/// Version de HAICtor tirée d'une étiquette ("v0.0.3" essai, "v0.1" livraison) ou de la version de l'exe ("0.0.3+abc").
/// Comparaison numérique indice par indice : 0.0.9 &lt; 0.0.10 &lt; 0.1. Un ancien suffixe ("1.3.0-beta1") reste
/// lu et précède la version de même numéro.
/// </summary>
public sealed record AppVersion(int Major, int Minor, int Patch, string? Suffix) : IComparable<AppVersion>
{
    public static AppVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
            value = value[1..];
        var plus = value.IndexOf('+');
        if (plus >= 0)
            value = value[..plus];
        string? suffix = null;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            suffix = value[(dash + 1)..];
            value = value[..dash];
            if (suffix.Length == 0)
                return null;
        }
        var parts = value.Split('.');
        if (parts.Length is < 2 or > 4)
            return null;
        var numbers = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                return null;
            if (i < 3)
                numbers[i] = number;
        }
        return new AppVersion(numbers[0], numbers[1], numbers[2], suffix);
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null)
            return 1;
        var result = Major.CompareTo(other.Major);
        if (result == 0)
            result = Minor.CompareTo(other.Minor);
        if (result == 0)
            result = Patch.CompareTo(other.Patch);
        if (result != 0)
            return result;
        return (Suffix, other.Suffix) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => string.Compare(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase),
        };
    }

    public bool IsNewerThan(AppVersion other) => CompareTo(other) > 0;

    /// <summary>Version d'essai : troisième indice non nul (X.Y.n) ou suffixe. Livraison : X.Y (X.Y.0).</summary>
    public bool IsTestVersion => Patch > 0 || Suffix is not null;

    public override string ToString() => Suffix is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Suffix}";
}
