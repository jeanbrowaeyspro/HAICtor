namespace HAICtor.Core.Stats;

/// <summary>Fenêtre d'une jauge : de sa remise à zéro précédente à la suivante.</summary>
public readonly record struct GaugeWindow(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Contains(DateTimeOffset at) => at >= Start && at < End;
}

/// <summary>
/// Courbe estimée d'une jauge là où HAICtor ne l'a pas relevée (HAICtor coupé, avant le premier relevé), d'après le coût des
/// réponses des sessions Claude Code. Fenêtres de la semaine : remises à zéro relevées, prolongées de 7 en 7 jours.
/// Fenêtres de 5 h : celles des relevés, sinon ouvertes par la première réponse après la fin de la précédente.
/// Dans une fenêtre qui contient le relevé de fin de trou, la hausse jusqu'à ce relevé est répartie au prorata du coût,
/// pour que la courbe estimée rejoigne exactement les relevés. Ailleurs, le % monte du coût divisé par les dollars par
/// point de % (<see cref="LimitEstimator.DollarsPerPercent"/>) : pas d'estimation tant que ce rapport est inconnu.
/// </summary>
public static class GaugeEstimate
{
    /// <summary>Écart entre deux relevés détaillés au-delà duquel la courbe des relevés s'interrompt.</summary>
    public static readonly TimeSpan Break = TimeSpan.FromMinutes(15);

    /// <summary>Même écart pour les relevés ramenés à un par heure.</summary>
    public static readonly TimeSpan CompactedBreak = TimeSpan.FromMinutes(65);

    /// <summary>Remises à zéro plus proches que cela : la même (l'heure annoncée varie un peu).</summary>
    private static readonly TimeSpan SameReset = TimeSpan.FromMinutes(30);

    /// <summary>Points estimés sur la durée affichée, au plus.</summary>
    private const int MaximumPoints = 1500;

    /// <summary>Écart toléré après un relevé : plus large pour les relevés ramenés à un par heure.</summary>
    public static TimeSpan BreakAfter(GaugeReading reading, DateTimeOffset now) =>
        reading.At < now - StatsDatabase.DetailedGauges ? CompactedBreak : Break;

    /// <summary>Segments estimés de la jauge sur [<paramref name="from"/>, <paramref name="now"/>], lus dans la base.</summary>
    public static IReadOnlyList<IReadOnlyList<GaugeReading>> Read(StatsDatabase database, GaugeKind kind,
        IReadOnlyList<GaugeReading> readings, DateTimeOffset from, DateTimeOffset now)
    {
        var perPercent = LimitEstimator.DollarsPerPercent(kind, database.Gauges(kind, now - LimitEstimator.History(kind), now), database.Costs);
        return Segments(kind, readings, database.Spending(from - LimitStatus.Window(kind), now), perPercent, from, now);
    }

    /// <summary>
    /// Segments estimés, chacun du relevé qui précède le trou (ou de <paramref name="from"/>) à celui qui le suit (ou à
    /// <paramref name="now"/>). Un segment s'arrête là où rien ne permet d'estimer, et rien avant la première réponse
    /// connue.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<GaugeReading>> Segments(GaugeKind kind, IReadOnlyList<GaugeReading> readings,
        IReadOnlyList<Spending> spending, double? dollarsPerPercent, DateTimeOffset from, DateTimeOffset now)
    {
        var segments = new List<IReadOnlyList<GaugeReading>>();
        if (now <= from)
            return segments;
        var windows = Windows(kind, readings, spending, from);
        if (windows.Count == 0)
            return segments;
        var cumulative = new double[spending.Count + 1];
        for (var i = 0; i < spending.Count; i++)
            cumulative[i + 1] = cumulative[i] + spending[i].Cost;
        var step = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(5).Ticks, (now - from).Ticks / MaximumPoints));

        GaugeReading? previous = null;
        foreach (var reading in readings.Where(r => r.At >= from && r.At <= now))
        {
            if (previous is null ? reading.At - from > Break : reading.At - previous.At > BreakAfter(previous, now))
                Fill(previous, reading);
            previous = reading;
        }
        if (previous is null || now - previous.At > BreakAfter(previous, now))
            Fill(previous, null);
        return segments;

        void Fill(GaugeReading? first, GaugeReading? last)
        {
            var (start, end) = (first?.At ?? from, last?.At ?? now);
            var times = new SortedSet<DateTimeOffset> { start, end };
            for (var at = new DateTimeOffset(start.Ticks / step.Ticks * step.Ticks + step.Ticks, start.Offset); at < end; at += step)
                times.Add(at);
            foreach (var window in windows)
            {
                // Montée jusqu'à la remise à zéro puis chute verticale.
                foreach (var edge in new[] { window.Start, window.End })
                {
                    if (edge > start && edge < end)
                    {
                        times.Add(edge);
                        times.Add(edge - TimeSpan.FromTicks(1));
                    }
                }
            }

            var points = new List<GaugeReading>();
            foreach (var at in times)
            {
                if (Value(at, first, last) is { } percent)
                    points.Add(new GaugeReading(at, Math.Clamp(percent, 0, 100), null));
                else
                    Close();
            }
            Close();

            // Un segment tout à 0 % n'apprend rien (fenêtres seules, sans rapport en dollars).
            void Close()
            {
                if (points.Count > 1 && points.Any(point => point.Percent > 0))
                    segments.Add([.. points]);
                points.Clear();
            }
        }

        double? Value(DateTimeOffset at, GaugeReading? first, GaugeReading? last)
        {
            if (first is null && (spending.Count == 0 || at < spending[0].At))
                return null;
            if (windows.FindLast(w => w.Contains(at)) is not { End.Ticks: > 0 } window)
                return 0;
            var (origin, basePercent) = first is not null && window.Contains(first.At) ? (first.At, first.Percent) : (window.Start, 0.0);
            if (last is not null && window.Contains(last.At))
            {
                var total = Cost(origin, last.At);
                var share = total > 0 ? Cost(origin, at) / total : (at - origin) / (last.At - origin);
                return basePercent + (last.Percent - basePercent) * share;
            }
            if (dollarsPerPercent is not { } perPercent)
                return origin == first?.At ? basePercent : null;
            return basePercent + Cost(origin, at) / perPercent;
        }

        double Cost(DateTimeOffset start, DateTimeOffset end) => CostTo(end) - CostTo(start);

        // Coût cumulé des réponses antérieures à l'heure donnée.
        double CostTo(DateTimeOffset at)
        {
            var (low, high) = (0, spending.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (spending[middle].At < at)
                    low = middle + 1;
                else
                    high = middle;
            }
            return cumulative[low];
        }
    }

    /// <summary>Fenêtres de la jauge qui touchent [<paramref name="from"/>, ...[, dans l'ordre.</summary>
    public static List<GaugeWindow> Windows(GaugeKind kind, IReadOnlyList<GaugeReading> readings, IReadOnlyList<Spending> spending,
        DateTimeOffset from)
    {
        var length = LimitStatus.Window(kind);
        var resets = new List<DateTimeOffset>();
        foreach (var reset in readings.Select(r => r.ResetsAt).OfType<DateTimeOffset>().Order())
            if (resets.Count == 0 || reset - resets[^1] > SameReset)
                resets.Add(reset);
        return kind == GaugeKind.SevenDay ? WeekWindows(resets, length, from) : FiveHourWindows(resets, length, spending);
    }

    /// <summary>Semaine : chaque remise à zéro relevée, et de 7 en 7 jours avant elle jusqu'à la précédente.</summary>
    private static List<GaugeWindow> WeekWindows(List<DateTimeOffset> resets, TimeSpan length, DateTimeOffset from)
    {
        var bounds = new SortedSet<DateTimeOffset>();
        for (var i = 0; i < resets.Count; i++)
        {
            var limit = i == 0 ? from - length : resets[i - 1] + SameReset;
            for (var at = resets[i]; at > limit; at -= length)
                bounds.Add(at);
        }
        var list = bounds.ToList();
        return [.. list.Zip(list.Skip(1), (start, end) => new GaugeWindow(start, end))];
    }

    /// <summary>5 h : fenêtres des relevés, sinon ouvertes par la première réponse qui suit la fin de la précédente.</summary>
    private static List<GaugeWindow> FiveHourWindows(List<DateTimeOffset> resets, TimeSpan length, IReadOnlyList<Spending> spending)
    {
        var known = resets.Select(reset => new GaugeWindow(reset - length, reset)).ToList();
        var windows = new List<GaugeWindow>(known);
        var end = DateTimeOffset.MinValue;
        foreach (var response in spending)
        {
            if (known.FindLast(w => w.Contains(response.At)) is { End.Ticks: > 0 } inside)
                end = inside.End;
            else if (response.At >= end)
            {
                var next = known.Where(w => w.Start > response.At).Select(w => w.Start).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
                end = response.At + length < next ? response.At + length : next;
                windows.Add(new GaugeWindow(response.At, end));
            }
        }
        return [.. windows.OrderBy(w => w.Start)];
    }
}
