namespace HAICtor.Core.Stats;

/// <summary>
/// Estimation des limites 5 h et semaine, qu'Anthropic ne publie pas : les relevés des jauges sont découpés en périodes
/// (une par remise à zéro), et le coût au tarif de l'API des réponses comptées sur chaque période est rapporté à la
/// hausse du % sur la même période. Le résultat, en dollars par point de %, donne la part de jauge d'une session.
/// </summary>
public static class LimitEstimator
{
    /// <summary>Durée sur laquelle se calcule la prévision 5 h.</summary>
    public static readonly TimeSpan ForecastSpan = TimeSpan.FromMinutes(30);

    /// <summary>Historique pris en compte pour chaque jauge.</summary>
    public static TimeSpan History(GaugeKind kind) => kind == GaugeKind.FiveHour ? TimeSpan.FromDays(14) : TimeSpan.FromDays(56);

    /// <summary>Hausse minimale d'une période pour qu'elle compte (le % est arrondi).</summary>
    public static double MinimumRise(GaugeKind kind) => kind == GaugeKind.FiveHour ? 3 : 1;

    /// <summary>
    /// Dollars par point de %, null tant qu'aucune période ne s'y prête.
    /// </summary>
    /// <param name="costs">Coût en dollars des réponses de chaque période demandée, dans l'ordre.</param>
    public static double? DollarsPerPercent(GaugeKind kind, IReadOnlyList<GaugeReading> readings,
        Func<IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)>, IReadOnlyList<double>> costs)
    {
        var periods = Periods(readings).Where(period => period.Last.Percent - period.First.Percent >= MinimumRise(kind)).ToList();
        var spent = costs([.. periods.Select(period => (period.First.At, period.Last.At))]);
        double dollars = 0, rise = 0;
        for (var i = 0; i < periods.Count; i++)
        {
            if (spent[i] <= 0)
                continue;
            dollars += spent[i];
            rise += periods[i].Last.Percent - periods[i].First.Percent;
        }
        return rise > 0 ? dollars / rise : null;
    }

    /// <summary>
    /// Périodes d'une même remise à zéro : premier et dernier relevé. Une nouvelle période commence quand le % baisse ou
    /// que l'heure de remise à zéro change de plus d'une demi-heure.
    /// </summary>
    public static IEnumerable<(GaugeReading First, GaugeReading Last)> Periods(IReadOnlyList<GaugeReading> readings)
    {
        if (readings.Count == 0)
            yield break;
        var first = readings[0];
        var last = first;
        foreach (var reading in readings.Skip(1))
        {
            var sameReset = reading.ResetsAt is { } reset && last.ResetsAt is { } previous && (reset - previous).Duration() <= TimeSpan.FromMinutes(30);
            if (reading.Percent < last.Percent || !sameReset)
            {
                yield return (first, last);
                first = reading;
            }
            last = reading;
        }
        yield return (first, last);
    }

    /// <summary>
    /// Heure prévue d'atteinte de 100 % au rythme des relevés de la dernière <paramref name="span"/>, null si la jauge ne
    /// monte pas, si les relevés depuis la dernière remise à zéro couvrent moins d'un tiers de la durée, ou si l'heure tombe après la remise à zéro.
    /// </summary>
    public static DateTimeOffset? Forecast(IReadOnlyList<GaugeReading> readings, DateTimeOffset now, TimeSpan span)
    {
        var recent = readings.Where(r => r.At >= now - span && r.At <= now).ToList();
        if (recent.Count < 2)
            return null;
        var (first, last) = Periods(recent).Last();
        var elapsed = last.At - first.At;
        if (elapsed < span / 3 || last.Percent <= first.Percent || last.Percent >= 100 || last.ResetsAt is not { } reset)
            return null;
        var perSecond = (last.Percent - first.Percent) / elapsed.TotalSeconds;
        var reached = last.At + TimeSpan.FromSeconds((100 - last.Percent) / perSecond);
        return reached < reset ? reached : null;
    }
}
