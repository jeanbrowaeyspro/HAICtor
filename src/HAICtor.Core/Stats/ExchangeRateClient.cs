using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace HAICtor.Core.Stats;

/// <summary>Taux dollar / euro : euros pour un dollar, et jour du taux.</summary>
public sealed record ExchangeRate(double EurosPerDollar, DateOnly Date);

/// <summary>
/// Lecture du taux de référence quotidien de la BCE (gratuit, sans clé). La BCE donne des dollars pour un euro :
/// le taux rendu est son inverse.
/// </summary>
public sealed class ExchangeRateClient(HttpClient http)
{
    public const string DailyUrl = "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml";

    /// <summary>Taux du jour, null en cas d'échec (hors ligne, réponse illisible).</summary>
    public async Task<ExchangeRate?> GetAsync(CancellationToken cancellation = default)
    {
        try
        {
            var xml = await http.GetStringAsync(DailyUrl, cancellation).ConfigureAwait(false);
            return Parse(xml);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>Taux lu dans la réponse de la BCE, null si illisible.</summary>
    public static ExchangeRate? Parse(string xml)
    {
        try
        {
            var cubes = XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "Cube").ToList();
            var usd = cubes.FirstOrDefault(e => (string?)e.Attribute("currency") == "USD");
            var day = cubes.FirstOrDefault(e => e.Attribute("time") is not null);
            if (usd is null || day is null
                || !double.TryParse((string?)usd.Attribute("rate"), NumberStyles.Float, CultureInfo.InvariantCulture, out var dollarsPerEuro)
                || dollarsPerEuro <= 0
                || !DateOnly.TryParse((string?)day.Attribute("time"), CultureInfo.InvariantCulture, out var date))
                return null;
            return new ExchangeRate(Math.Round(1 / dollarsPerEuro, 4), date);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
