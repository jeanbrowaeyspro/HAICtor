using HAICtor.Core.ClaudeCode;
using HAICtor.Core.Extensions;
using HAICtor.Core.Prerequisites;

namespace HAICtor.Tests;

/// <summary>Alerte de changement de Claude Code : réglage, bandeau (affiché, fermé, rouvert), contrôle de santé, rapport.</summary>
public sealed class ClaudeCodeWatchTests
{
    private sealed class FailingExtensions : IClaudeExtensions
    {
        public bool IsAvailable => true;

        public Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellation = default) =>
            Task.FromResult(new ProcessResult(1, ""));
    }

    private static (ClaudeCodeWatch Watch, FormatDrift Drift, bool[] Enabled) Create(bool enabled = true,
        Func<Task<IReadOnlyList<HealthIssue>>>? check = null)
    {
        // Sans contexte de synchronisation, les mises à jour de l'alerte s'exécutent aussitôt.
        SynchronizationContext.SetSynchronizationContext(null);
        var drift = new FormatDrift((_, _, _) => { });
        var version = new ClaudeCodeVersion();
        version.Set("2.2.0");
        var state = new[] { enabled };
        return (new ClaudeCodeWatch(drift, version, () => state[0], check ?? (() => Task.FromResult<IReadOnlyList<HealthIssue>>([]))), drift, state);
    }

    [Fact]
    public void Banner_IsHiddenWhenDisabledOrWithoutDrift()
    {
        var (watch, drift, enabled) = Create(enabled: false);
        drift.Report(FunctionFamily.Statistics, "ligne illisible");
        Assert.False(watch.IsBannerVisible);

        enabled[0] = true;
        Assert.True(watch.IsBannerVisible);
        Assert.Equal(1, watch.DegradedCount);

        var (calm, _, _) = Create();
        Assert.False(calm.IsBannerVisible);
    }

    [Fact]
    public void Banner_ReopensOnlyOnNewDrift()
    {
        var (watch, drift, _) = Create();
        drift.Report(FunctionFamily.StatusLine, "entrée illisible");
        Assert.True(watch.IsBannerVisible);

        watch.Dismiss();
        Assert.False(watch.IsBannerVisible);
        drift.Report(FunctionFamily.StatusLine, "entrée illisible");
        Assert.False(watch.IsBannerVisible);

        drift.Report(FunctionFamily.Activity, "notification inconnue");
        Assert.True(watch.IsBannerVisible);
        Assert.Equal(2, watch.DegradedCount);
    }

    [Fact]
    public async Task HealthCheck_MarksFamiliesOfFailedChecks()
    {
        var missing = Path.Combine(Path.GetTempPath(), "haictor-absent-" + Guid.NewGuid().ToString("N"));
        var issues = await new ClaudeCodeHealthCheck(new FailingExtensions(), missing, Path.Combine(missing, "relay.exe")).RunAsync();

        var families = issues.Select(issue => issue.Family).ToHashSet();
        Assert.Contains(FunctionFamily.History, families);
        Assert.Contains(FunctionFamily.StatusLine, families);
        Assert.Contains(FunctionFamily.Activity, families);
        Assert.Contains(FunctionFamily.Extensions, families);
    }

    [Fact]
    public async Task RunCheck_DegradesFamiliesAndIsSkippedWhenDisabled()
    {
        var calls = 0;
        var (watch, _, enabled) = Create(enabled: false, check: () =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<HealthIssue>>([new(FunctionFamily.Extensions, "commande en échec")]);
        });
        await watch.RunCheckAsync();
        Assert.Equal(0, calls);

        enabled[0] = true;
        await watch.OnSettingChangedAsync();
        Assert.Equal(1, calls);
        Assert.True(watch.Families.Single(family => family.Family == FunctionFamily.Extensions).IsDegraded);
        Assert.True(watch.IsBannerVisible);
    }

    [Fact]
    public void Report_HasVersionsAndDegradedFamiliesOnly()
    {
        var (watch, drift, _) = Create();
        drift.Report(FunctionFamily.History, "ligne de .jsonl sans type");

        var report = watch.BuildReport();

        Assert.Contains("2.2.0", report);
        Assert.Contains(ClaudeCodeFormat.ValidatedVersion, report);
        Assert.Contains("ligne de .jsonl sans type", report);
        Assert.DoesNotContain(Path.GetTempPath(), report);
    }
}
