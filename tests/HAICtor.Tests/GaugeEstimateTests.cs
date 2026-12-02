using HAICtor.Core.Stats;

namespace HAICtor.Tests;

/// <summary>Courbe estimée des jauges là où HAICtor ne les a pas relevées.</summary>
public sealed class GaugeEstimateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.FromHours(1));

    /// <summary>Remise à zéro de la semaine : vendredi 6 h.</summary>
    private static readonly DateTimeOffset Reset = new(2026, 11, 20, 6, 0, 0, TimeSpan.FromHours(1));

    private static GaugeReading Week(DateTimeOffset at, double percent) => new(at, percent, Reset);

    private static double At(IReadOnlyList<GaugeReading> segment, DateTimeOffset at) => segment.Single(r => r.At == at).Percent;

    [Fact]
    public void Gap_between_readings_follows_the_spending_and_joins_both_ends()
    {
        var (before, after) = (Now.AddHours(-12), Now);
        GaugeReading[] readings = [Week(before, 30), Week(after, 40)];
        Spending[] spending = [new(Now.AddHours(-10), 1), new(Now.AddHours(-4), 3)];

        var segments = GaugeEstimate.Segments(GaugeKind.SevenDay, readings, spending, null, before, Now);

        var segment = Assert.Single(segments);
        Assert.Equal(30, At(segment, before));
        Assert.Equal(40, At(segment, after));
        Assert.Equal(32.5, At(segment, Now.AddHours(-8)));
    }

    [Fact]
    public void Before_the_first_reading_the_cost_gives_the_percent_and_drops_at_each_reset()
    {
        var first = Now;
        var previousReset = Reset.AddDays(-7);
        Spending[] spending = [new(previousReset.AddDays(-1), 4), new(previousReset.AddHours(1), 2), new(first.AddHours(-2), 2)];

        var segments = GaugeEstimate.Segments(GaugeKind.SevenDay, [Week(first, 20)], spending, 0.5, Now.AddDays(-10), Now);

        var segment = Assert.Single(segments);
        Assert.Equal(8, At(segment, previousReset - TimeSpan.FromTicks(1)));
        Assert.Equal(0, At(segment, previousReset));
        Assert.Equal(20, At(segment, first));
        // Fenêtre du premier relevé : ses 20 % répartis au prorata du coût (2 $ sur 4).
        Assert.Equal(10, segment.Last(r => r.At < first.AddHours(-2)).Percent, 6);
    }

    [Fact]
    public void Without_dollars_per_percent_older_windows_are_left_blank()
    {
        var first = Now;
        Spending[] spending = [new(Reset.AddDays(-9), 4), new(first.AddHours(-2), 2)];

        var segments = GaugeEstimate.Segments(GaugeKind.SevenDay, [Week(first, 20)], spending, null, Now.AddDays(-10), Now);

        var segment = Assert.Single(segments);
        Assert.Equal(Reset.AddDays(-7), segment[0].At);
        Assert.Equal(20, segment[^1].Percent);
    }

    [Fact]
    public void Five_hour_windows_open_with_the_first_response_after_the_previous_one()
    {
        var start = Now.AddHours(-20);
        Spending[] spending = [new(start, 1), new(start.AddHours(2), 1), new(start.AddHours(6), 1), new(start.AddHours(7), 1)];

        var windows = GaugeEstimate.Windows(GaugeKind.FiveHour, [], spending, start);

        Assert.Equal([new GaugeWindow(start, start.AddHours(5)), new GaugeWindow(start.AddHours(6), start.AddHours(11))], windows);
    }

    [Fact]
    public void Five_hour_estimate_starts_with_the_first_response_and_is_zero_outside_any_window()
    {
        var start = Now.AddHours(-20);
        Spending[] spending = [new(start.AddHours(1), 2)];

        var segment = Assert.Single(GaugeEstimate.Segments(GaugeKind.FiveHour, [], spending, 0.1, start, Now));

        Assert.Equal(start.AddHours(1), segment[0].At);
        Assert.Equal(20, At(segment, start.AddHours(6) - TimeSpan.FromTicks(1)));
        Assert.Equal(0, At(segment, start.AddHours(6)));
    }
}
