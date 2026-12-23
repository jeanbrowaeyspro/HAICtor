using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;
using HAICtor.Core.Stats;
using HAICtor.Core.Storage;
using System.Net.Http;
using HAICtor.Core.Activity;
using HAICtor.Core.ViewModels;
using HAICtor.Statistics;
using HAICtor.Theming;
using Microsoft.Data.Sqlite;

namespace HAICtor.Tests;

/// <summary>Fenêtre Statistiques : rapport lu dans la base, rattachement à l'arborescence, rendu hors écran.</summary>
public sealed class StatisticsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 15, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();
    private readonly StatsDatabase _database;
    private readonly Workspace _workspace;
    private readonly Session _known;

    public StatisticsTests()
    {
        _database = new StatsDatabase(Path.Combine(_temp.Path, "stats.db"));
        var project = new Project { Name = "HAICtor", Folder = @"C:\Dev\HAICtor", Environments = [new EnvironmentProfile { Name = "Local" }] };
        _workspace = new Workspace { Groups = [new Group { Name = "Logiciels", Projects = [project] }] };
        _known = new Session { Name = "Statistiques", EnvironmentId = project.Environments[0].Id, ProjectId = project.Id };

        var state = new FileState(1, null, 1, DateTime.UtcNow);
        _database.Save("a", state,
        [
            Record("m1", _known.ClaudeSessionId.ToString(), "claude-opus-5-5", Now.AddDays(-1)),
            Record("m2", _known.ClaudeSessionId.ToString(), "claude-sonnet-5-5", Now),
        ], new SessionRow(_known.ClaudeSessionId.ToString(), @"C:\Dev\HAICtor", null, null));
        _database.Save("b", state, [Record("m3", "folder-session", "claude-haiku-5-5", Now.AddDays(-40))],
            new SessionRow("folder-session", @"C:\Dev\HAICtor\", null, "Titre CLI"));
        _database.Save("c", state, [Record("m4", "elsewhere", "claude-opus-5-5", Now.AddDays(-2))],
            new SessionRow("elsewhere", @"D:\Autre", null, null));
        _database.AddGauge(GaugeKind.FiveHour, new GaugeReading(Now.AddHours(-3), 20, null));
        _database.AddGauge(GaugeKind.FiveHour, new GaugeReading(Now.AddHours(-1), 45, null));
        _database.AddGauge(GaugeKind.SevenDay, new GaugeReading(Now.AddDays(-3), 10, null));
        _database.AddGauge(GaugeKind.SevenDay, new GaugeReading(Now.AddHours(-1), 32, null));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private static UsageRecord Record(string id, string session, string model, DateTimeOffset at) =>
        new(id, session, null, at, model, "high", new TokenCounts(1000, 200, 30000, 4000, 5000, 0), false);

    private StatsPlaces Places() => new(_workspace, [_known]);

    [Fact]
    public void Read_buckets_days_by_model()
    {
        var report = StatisticsReport.Read(_database, Places(), StatsPeriod.Day, Now);

        Assert.Equal(30, report.Bars.Count);
        Assert.Equal(["Opus 5.5", "Sonnet 5.5"], report.Models.Select(model => model.Name));
        Assert.True(report.Bars[^1].Values[1] > 0);
        Assert.True(report.Bars[^2].Values[0] > 0);
        Assert.Equal(2, report.Sessions.Count);
        Assert.Equal(2, report.FiveHour.Count);
        Assert.Equal(2, report.Week.Count);
        Assert.True(report.Now - report.WeekFrom >= StatisticsReport.MinimumWeekSpan);
    }

    [Fact]
    public void Account_readings_keep_separate_histories_and_only_record_reported_windows()
    {
        using var gauges = new GaugeRecorder(_database, new UsageTracker(), Now);
        var updates = 0;
        gauges.Recorded += (_, _) => updates++;
        var reset = Now.AddDays(2);
        gauges.RecordCodex(new(new(14, null), new(9, reset), null), Now.AddHours(-1));
        gauges.RecordCodex(new(new(17, null), null, null), Now);
        gauges.RecordCodex(new(null, null, new(85, null)), Now);

        var report = StatisticsReport.Read(_database, Places(), StatsPeriod.Day, Now);
        Assert.Equal(2, updates);
        Assert.Equal([20d, 45d], report.FiveHour.Select(r => r.Percent));
        Assert.Equal([10d, 32d], report.Week.Select(r => r.Percent));
        Assert.Equal([14d, 17d], report.CodexFiveHour.Select(r => r.Percent));
        Assert.Equal(new GaugeReading(Now.AddHours(-1), 9, reset), Assert.Single(report.CodexWeek));
    }

    [Fact]
    public void Codex_gauges_follow_the_same_periods_as_Claude()
    {
        using var gauges = new GaugeRecorder(_database, new UsageTracker(), Now);
        gauges.RecordCodex(new(new(1, null), new(2, null), null), Now.AddDays(-40));
        gauges.RecordCodex(new(new(3, null), new(4, null), null), Now.AddDays(-8));
        _database.CompactGauges(Now);

        var day = StatisticsReport.Read(_database, Places(), StatsPeriod.Day, Now);
        var month = StatisticsReport.Read(_database, Places(), StatsPeriod.Month, Now);
        Assert.Empty(month.CodexFiveHour);
        Assert.Equal(4, Assert.Single(day.CodexWeek).Percent);
        Assert.Equal([2d, 4d], month.CodexWeek.Select(r => r.Percent));
    }

    [Fact]
    public void Read_months_includes_older_sessions()
    {
        var report = StatisticsReport.Read(_database, Places(), StatsPeriod.Month, Now);

        Assert.Equal(12, report.Bars.Count);
        Assert.Contains(report.Models, model => model.Name == "Haiku 5.5");
        Assert.Equal(3, report.Sessions.Count);
    }

    [Fact]
    public void ModelColor_is_stable_and_distinct_per_model()
    {
        var first = _database.ModelColors(["Opus 5.5", "Sonnet 5.5"]);
        var opus = first["Opus 5.5"];
        var sonnet = first["Sonnet 5.5"];
        Assert.Equal(opus, _database.ModelColors(["Opus 5.5"])["Opus 5.5"]);
        Assert.Equal(sonnet, _database.ModelColors(["Sonnet 5.5", "Opus 5.5"])["Sonnet 5.5"]);
        Assert.NotEqual(opus, sonnet);
        Assert.InRange(opus, 0, StatsDatabase.ModelColorCount - 1);
        Assert.InRange(sonnet, 0, StatsDatabase.ModelColorCount - 1);
    }

    [Fact]
    public void Models_of_one_chart_get_distinct_colors_even_after_more_models_than_the_palette()
    {
        // Plus de modèles rencontrés que de couleurs : un modèle ancien peut partager sa couleur avec un autre.
        var old = Enumerable.Range(1, StatsDatabase.ModelColorCount + 2).Select(i => $"Ancien {i}").ToList();
        foreach (var name in old)
            _database.ModelColors([name]);

        var chart = _database.ModelColors(["Ancien 1", "Ancien 11", "Ancien 12"]);

        Assert.Equal(3, chart.Values.Distinct().Count());
        Assert.Equal(_database.ModelColors(["Ancien 1"])["Ancien 1"], chart["Ancien 1"]);
    }

    [Fact]
    public void Places_attach_sessions_to_the_workspace_tree()
    {
        Localizer.Instance.SetLanguage(LanguageChoice.English);
        var report = StatisticsReport.Read(_database, Places(), StatsPeriod.Month, Now);

        Assert.Equal(["Logiciels", "HAICtor", "Other folders", @"D:\Autre"], report.Tree.Select(row => row.Name));
        Assert.Equal(1, report.Tree.Single(row => row.Name == "HAICtor").Level);
        var known = report.Sessions.Single(row => row.HaictorId == _known.Id);
        Assert.Equal("Statistiques", known.Name);
        Assert.Equal("Logiciels / HAICtor", known.Place);
        Assert.Equal("Logiciels / HAICtor", report.Sessions.Single(row => row.SessionId == "folder-session").Place);
        Assert.Equal("Titre CLI", report.Sessions.Single(row => row.SessionId == "folder-session").Name);
    }

    [Fact]
    public void Week_bucket_starts_on_monday() =>
        Assert.Equal(new DateTime(2026, 11, 16), StatisticsReport.BucketOf(StatsPeriod.Week, new DateTime(2026, 11, 22, 18, 0, 0)));

    /// <summary>Courbe semaine : 4 semaines au moins sur 30 jours, début de la première barre sinon.</summary>
    [Fact]
    public void Week_gauge_starts_with_the_period()
    {
        var now = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 18)));
        Assert.Equal(new DateTime(2026, 10, 20), StatisticsReport.WeekStart(StatsPeriod.Day, now).LocalDateTime.Date);
        Assert.Equal(new DateTime(2026, 8, 31), StatisticsReport.WeekStart(StatsPeriod.Week, now).LocalDateTime);
        Assert.Equal(new DateTime(2025, 12, 1), StatisticsReport.WeekStart(StatsPeriod.Month, now).LocalDateTime);
    }

    [Fact]
    public async Task ViewModel_formats_lines_with_tokens_only()
    {
        Localizer.Instance.SetLanguage(LanguageChoice.English);
        var model = new StatisticsViewModel(_database, Places, () => Now) { Period = StatsPeriod.Month };
        await model.RefreshAsync();

        Assert.True(model.HasData);
        Assert.Contains("tokens", model.TotalText);
        Assert.DoesNotContain("€", model.TotalText);
        Assert.Equal(StatisticsViewModel.IndentStep, model.Tree.Single(line => line.Name == "HAICtor").Indent);
        Assert.Contains(model.Efforts, line => line.Effort == "high");
    }

    /// <summary>Attend une tâche sur le fil de l'interface en laissant passer ses suites.</summary>
    private static void Wait(Task task)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [Fact]
    public void Gauge_charts_compare_both_accounts_in_each_theme_and_language()
    {
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? _temp.Path;
        var paths = new AppPaths(_temp.Path);
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.Now.ToUnixTimeSeconds());
        var reset = now.AddHours(-4);
        for (var i = 0; i <= 40; i++)
        {
            var at = now.AddMinutes((i - 40) * 15);
            _database.AddGauge(GaugeKind.FiveHour, new(at, 10 + i % 20 * 3, null));
            _database.AddGauge(GaugeKind.FiveHour, new(at, 5 + (i + 8) % 20 * 2, null), SessionProvider.Codex);
            _database.AddGauge(GaugeKind.SevenDay, new(at, 32 + i / 4, now.AddDays(1)));
            _database.AddGauge(GaugeKind.SevenDay, new(at, at < reset ? 70 + i / 4 : 9, at < reset ? reset : reset.AddDays(7)), SessionProvider.Codex);
        }
        UiThread.Run(() =>
        {
            var language = Localizer.Instance.Choice;
            using var theme = new ThemeManager(UiThread.Application);
            using var http = new HttpClient();
            using var statistics = new StatisticsService(paths, new UsageTracker(), () => [], http);
            theme.Apply(ThemeChoice.Dark);
            var window = new StatisticsWindow(statistics, Places, _ => { }, theme);
            try
            {
                Wait(window.Model.RefreshAsync());
                window.FiveHourDay1.IsChecked = true;
                var content = (System.Windows.FrameworkElement)window.Content;
                foreach (var choice in new[] { ThemeChoice.Dark, ThemeChoice.Light })
                foreach (var lang in new[] { LanguageChoice.French, LanguageChoice.English })
                {
                    theme.Apply(choice);
                    Localizer.Instance.SetLanguage(lang);
                    content.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                    UiThread.Render(content, 640, 680, Path.Combine(captures, $"gauges-{choice}-{lang}.png"));
                    var texts = SubagentsPanelRenderTests.VisibleTexts(content);
                    Assert.Equal(2, texts.Count(text => text == "Claude"));
                    Assert.Equal(2, texts.Count(text => text == "ChatGPT"));
                    foreach (var chart in new[] { window.FiveHourChart, window.WeekChart })
                    {
                        Assert.Equal(["Claude", "ChatGPT"], chart.Series.Select(s => s.Name));
                        Assert.NotEqual(chart.Series[0].Brush, chart.Series[1].Brush);
                        Assert.Empty(chart.Series[1].Estimate);
                        var tip = chart.DescribeAt(now);
                        Assert.Contains("Claude", tip);
                        Assert.Contains("ChatGPT", tip);
                        Assert.Contains(TokenFormat.Percent(chart == window.FiveHourChart ? 21 : 9), tip);
                    }
                }
            }
            finally
            {
                window.Close();
                theme.Apply(ThemeChoice.Light);
                Localizer.Instance.SetLanguage(language);
            }
        });
    }

    [Fact]
    public void Window_renders_dark_and_french()
    {
        var captures = Environment.GetEnvironmentVariable("HAICTOR_CAPTURES") ?? _temp.Path;
        var paths = new AppPaths(_temp.Path);
        UiThread.Run(() =>
        {
            Localizer.Instance.SetLanguage(LanguageChoice.French);
            using var theme = new ThemeManager(UiThread.Application);
            theme.Apply(ThemeChoice.Dark);
            using var http = new HttpClient();
            using var statistics = new StatisticsService(paths, new UsageTracker(), () => [], http);
            var window = new StatisticsWindow(statistics, Places, _ => { }, theme);
            try
            {
                window.Model.Period = StatsPeriod.Month;
                Wait(window.Model.RefreshAsync());
                var content = (System.Windows.FrameworkElement)window.Content;
                UiThread.Render(content, 980, 1600, Path.Combine(captures, "statistiques.png"));

                var texts = SubagentsPanelRenderTests.VisibleTexts(content);
                Assert.Contains("Jetons par modèle", texts);
                Assert.Contains("Jauge 5 h", texts);
                Assert.Contains("Jauge semaine", texts);
                Assert.Contains("Détail", texts);
                Assert.DoesNotContain("Sessions les plus lourdes", texts);

                window.DetailsExpander.IsExpanded = true;
                window.FiveHourDay1.IsChecked = true;
                UiThread.Render(content, 980, 2400, Path.Combine(captures, "statistiques-detail.png"));
                texts = SubagentsPanelRenderTests.VisibleTexts(content);
                Assert.Contains("Sessions les plus lourdes", texts);
                Assert.DoesNotContain("Valeur API", texts);
                Assert.DoesNotContain("Équivalents", texts);
                Assert.Equal(TimeSpan.FromDays(1), window.FiveHourChart.To - window.FiveHourChart.From);
                Assert.True(window.WeekChart.To - window.WeekChart.From >= StatisticsReport.MinimumWeekSpan);
                Assert.Contains("Statistiques", texts);
                Assert.DoesNotContain("Pas encore de statistiques sur cette période. L'historique est lu en tâche de fond.", texts);
            }
            finally
            {
                window.Close();
                Localizer.Instance.SetLanguage(LanguageChoice.English);
            }
        });
    }
}
