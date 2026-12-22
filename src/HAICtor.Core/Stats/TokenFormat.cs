using System.Globalization;
using HAICtor.Core.Localization;

namespace HAICtor.Core.Stats;

/// <summary>Écriture courte des nombres de tokens et des montants, dans la culture courante.</summary>
public static class TokenFormat
{
    /// <summary>"850", "12,3 k", "4,5 M", "1,2 Md".</summary>
    public static string Short(double tokens)
    {
        var (value, suffix) = Math.Abs(tokens) switch
        {
            >= 1e9 => (tokens / 1e9, Localizer.Instance["B"]),
            >= 1e6 => (tokens / 1e6, "M"),
            >= 1e3 => (tokens / 1e3, "k"),
            _ => (tokens, ""),
        };
        var number = value.ToString(Math.Abs(value) >= 100 || suffix.Length == 0 ? "N0" : "0.#", CultureInfo.CurrentCulture);
        return suffix.Length == 0 ? number : $"{number} {suffix}";
    }

    /// <summary>Montant en euros au taux donné : "12,40 €".</summary>
    public static string Euros(double dollars, double eurosPerDollar) =>
        (dollars * eurosPerDollar).ToString("N2", CultureInfo.CurrentCulture) + " €";

    /// <summary>Prix d'un modèle par million de tokens, entrée puis sortie : "4 $ / 20 $".</summary>
    public static string Price(ModelPrice price) => Localizer.Instance.Format("${0} / ${1}",
        price.Input.ToString("0.###", CultureInfo.CurrentCulture), price.Output.ToString("0.###", CultureInfo.CurrentCulture));

    /// <summary>Pourcentage arrondi : "7 %", "< 1 %".</summary>
    public static string Percent(double percent) =>
        percent > 0 && percent < 1 ? Localizer.Instance["< 1%"] : Localizer.Instance.Format("{0}%", (int)Math.Round(percent, MidpointRounding.AwayFromZero));
}
