using System.Net;
using System.Net.Http;
using HAICtor.Core.Activity;
using HAICtor.Core.Relay;
using HAICtor.Core.Usage;
using HAICtor.Core.ViewModels;

namespace HAICtor.Tests;

/// <summary>Faux service HTTP : aucune requête ne sort, chaque réponse est donnée par le test.</summary>
internal sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Appelé à chaque requête, après la réponse.</summary>
    public Action? Sent { get; set; }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var response = respond(request);
        Sent?.Invoke();
        return Task.FromResult(response);
    }
}

public class AccountUsageClientTests
{
    private const string Sample = """
        {"five_hour":{"utilization":2.0,"resets_at":"2026-11-13T19:30:00.123456+00:00"},
         "seven_day":{"utilization":0.0,"resets_at":null},
         "seven_day_opus":{"utilization":12.0,"resets_at":"2026-11-20T00:00:00+00:00"},
         "seven_day_oauth_apps":null,
         "extra_usage":{"is_enabled":false,"monthly_limit":null,"used_credits":null,"utilization":null}}
        """;

    [Fact]
    public void Parse_reads_both_windows()
    {
        var usage = AccountUsageClient.Parse(Sample);
        Assert.NotNull(usage);
        Assert.Equal(2.0, usage.FiveHour!.Percent);
        Assert.Equal(new DateTimeOffset(2026, 11, 13, 19, 30, 0, 123, TimeSpan.Zero).AddTicks(4560), usage.FiveHour.ResetsAt);
        Assert.Equal(new UsageGauge(0, null), usage.SevenDay);
    }

    [Fact]
    public void Parse_keeps_a_missing_window_unknown()
    {
        var usage = AccountUsageClient.Parse("""{"five_hour":null,"seven_day":{"utilization":93.5,"resets_at":"2026-11-15T08:00:00Z"}}""");
        Assert.NotNull(usage);
        Assert.Null(usage.FiveHour);
        Assert.Equal(new UsageGauge(93.5, new DateTimeOffset(2026, 11, 15, 8, 0, 0, TimeSpan.Zero)), usage.SevenDay);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"five_hour":null,"seven_day":null}""")]
    [InlineData("""{"five_hour":{"utilization":"12"}}""")]
    public void Parse_rejects_responses_without_limits(string json) => Assert.Null(AccountUsageClient.Parse(json));

    [Fact]
    public async Task Request_carries_the_token_and_the_beta_header()
    {
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Json(Sample));
        var client = new AccountUsageClient(new HttpClient(handler));

        var result = await client.GetAsync("jeton-de-test");

        Assert.Equal(AccountUsageError.None, result.Error);
        Assert.Equal(2.0, result.Usage!.FiveHour!.Percent);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.anthropic.com/api/oauth/usage", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("jeton-de-test", request.Headers.Authorization.Parameter);
        Assert.Equal("oauth-2025-04-20", Assert.Single(request.Headers.GetValues("anthropic-beta")));
        Assert.Equal("HAICtor/1", request.Headers.UserAgent.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AccountUsageError.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, AccountUsageError.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests, AccountUsageError.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, AccountUsageError.Failed)]
    [InlineData(HttpStatusCode.OK, AccountUsageError.Failed)]
    public async Task Errors_give_no_usage(HttpStatusCode status, AccountUsageError expected)
    {
        var client = new AccountUsageClient(new HttpClient(new FakeHttpHandler(_ => FakeHttpHandler.Json("{}", status))));
        var result = await client.GetAsync("jeton-de-test");
        Assert.Null(result.Usage);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public async Task Rate_limit_returns_the_delay_asked()
    {
        var client = new AccountUsageClient(new HttpClient(new FakeHttpHandler(_ =>
        {
            var response = FakeHttpHandler.Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return response;
        })));
        var result = await client.GetAsync("jeton-de-test");
        Assert.Equal(TimeSpan.FromMinutes(10), result.RetryAfter);
    }

    [Fact]
    public async Task Network_error_does_not_throw()
    {
        var client = new AccountUsageClient(new HttpClient(new FakeHttpHandler(_ => throw new HttpRequestException("hors ligne"))));
        var result = await client.GetAsync("jeton-de-test");
        Assert.Equal(AccountUsageError.Failed, result.Error);
    }
}

public class ClaudeCredentialsTests
{
    [Fact]
    public void Reads_the_token_and_its_expiry_in_milliseconds()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, ClaudeCredentials.FileName);
        File.WriteAllText(path, """{"claudeAiOauth":{"accessToken":"faux-jeton","refreshToken":"x","expiresAt":1763050000000,"scopes":["user:inference"]}}""");

        var token = ClaudeCredentials.Read(path);

        Assert.NotNull(token);
        Assert.Equal("faux-jeton", token.AccessToken);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1763050000000), token.ExpiresAt);
        Assert.DoesNotContain("faux-jeton", token.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"claudeAiOauth":{}}""")]
    [InlineData("""{"claudeAiOauth":{"accessToken":""}}""")]
    [InlineData("""{"claudeAiOauth":"faux"}""")]
    public void No_token_in_the_file(string json) => Assert.Null(ClaudeCredentials.Parse(json));

    [Fact]
    public void Missing_file_gives_no_token()
    {
        using var temp = new TempDirectory();
        Assert.Null(ClaudeCredentials.Read(Path.Combine(temp.Path, ClaudeCredentials.FileName)));
    }

    [Fact]
    public void Token_without_expiry_never_expires()
    {
        var token = ClaudeCredentials.Parse("""{"claudeAiOauth":{"accessToken":"faux-jeton"}}""");
        Assert.NotNull(token);
        Assert.False(token.IsExpired(DateTimeOffset.MaxValue));
    }
}

public class AccountUsagePollerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 15, 47, 0, TimeSpan.FromHours(1));

    private const string Response = """{"five_hour":{"utilization":2,"resets_at":"2026-11-13T19:30:00Z"},"seven_day":{"utilization":0,"resets_at":"2026-11-20T08:00:00Z"}}""";

    private sealed class Setup
    {
        public Setup(Func<HttpRequestMessage, HttpResponseMessage> respond, OAuthToken? token)
        {
            Handler = new FakeHttpHandler(respond);
            Token = token;
            Poller = new AccountUsagePoller(new AccountUsageClient(new HttpClient(Handler)), Tracker, () => Token, () => Clock);
        }

        public FakeHttpHandler Handler { get; }
        public UsageTracker Tracker { get; } = new();
        public AccountUsagePoller Poller { get; }
        public OAuthToken? Token { get; set; }
        public DateTimeOffset Clock { get; set; } = Now;
    }

    private static OAuthToken ValidToken => new("faux-jeton", Now.AddHours(8));

    [Fact]
    public async Task Success_updates_the_limits_and_polls_again_in_a_minute()
    {
        var setup = new Setup(_ => FakeHttpHandler.Json(Response), ValidToken);

        Assert.Equal(AccountUsagePoller.Interval, await setup.Poller.PollAsync());

        var current = setup.Tracker.Current(Now);
        Assert.NotNull(current);
        Assert.Equal(UsageSource.Account, current.Source);
        Assert.Equal(Now, current.At);
        Assert.Equal(2, current.FiveHour!.Percent);
        Assert.Equal(0, current.SevenDay!.Percent);
    }

    [Fact]
    public async Task Missing_or_expired_token_makes_no_call()
    {
        var setup = new Setup(_ => FakeHttpHandler.Json(Response), null);
        Assert.Equal(AccountUsagePoller.Interval, await setup.Poller.PollAsync());
        setup.Token = new OAuthToken("faux-jeton", Now.AddSeconds(-1));
        Assert.Equal(AccountUsagePoller.Interval, await setup.Poller.PollAsync());
        Assert.Empty(setup.Handler.Requests);
        Assert.Null(setup.Tracker.Current(Now));
    }

    [Fact]
    public async Task Errors_keep_the_last_value_and_wait_longer()
    {
        var status = HttpStatusCode.OK;
        var setup = new Setup(_ => FakeHttpHandler.Json(Response, status), ValidToken);
        await setup.Poller.PollAsync();

        status = HttpStatusCode.Unauthorized;
        Assert.Equal(AccountUsagePoller.FirstRetry, await setup.Poller.PollAsync());
        Assert.Equal(AccountUsagePoller.FirstRetry * 2, await setup.Poller.PollAsync());
        status = HttpStatusCode.InternalServerError;
        for (var i = 0; i < 10; i++)
            await setup.Poller.PollAsync();
        Assert.Equal(AccountUsagePoller.MaxRetry, await setup.Poller.PollAsync());
        Assert.Equal(2, setup.Tracker.Current(Now)!.FiveHour!.Percent);

        status = HttpStatusCode.OK;
        Assert.Equal(AccountUsagePoller.Interval, await setup.Poller.PollAsync());
        status = HttpStatusCode.Unauthorized;
        Assert.Equal(AccountUsagePoller.FirstRetry, await setup.Poller.PollAsync());
    }

    [Fact]
    public async Task Rate_limit_waits_at_least_the_delay_asked()
    {
        var setup = new Setup(_ =>
        {
            var response = FakeHttpHandler.Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return response;
        }, ValidToken);
        Assert.Equal(TimeSpan.FromMinutes(10), await setup.Poller.PollAsync());
    }

    [Fact]
    public async Task Polls_at_start_then_on_request_but_not_during_an_error_wait()
    {
        var status = HttpStatusCode.OK;
        var setup = new Setup(_ => FakeHttpHandler.Json(Response, status), ValidToken);
        var calls = new SemaphoreSlim(0);
        setup.Handler.Sent = () => calls.Release();
        using (setup.Poller)
        {
            setup.Poller.Start();
            Assert.True(await calls.WaitAsync(TimeSpan.FromSeconds(10)), "première interrogation au démarrage");

            // Juste après un appel : demande ignorée.
            setup.Poller.RequestRefresh();
            Assert.False(await calls.WaitAsync(TimeSpan.FromMilliseconds(300)));

            status = HttpStatusCode.InternalServerError;
            setup.Clock = Now.AddSeconds(15);
            setup.Poller.RequestRefresh();
            Assert.True(await calls.WaitAsync(TimeSpan.FromSeconds(10)), "interrogation à la fin d'une réponse");

            // Erreur : pas de nouvel appel avant la fin de l'attente.
            await Task.Delay(300);
            setup.Clock = Now.AddSeconds(60);
            setup.Poller.RequestRefresh();
            Assert.False(await calls.WaitAsync(TimeSpan.FromMilliseconds(300)));
        }
        Assert.Equal(2, setup.Handler.Requests.Count);
    }
}

public class AccountUsageTrackerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 15, 47, 0, TimeSpan.FromHours(1));

    /// <summary>Barre d'état écrite sans aucun appel : valeurs anciennes gardées par Claude Code.</summary>
    private static StatusReading StaleStatusLine(DateTimeOffset at) => new(new StatusLineData(null, null,
        new UsageWindow(56, Now.Date.AddHours(17)), new UsageWindow(93, Now.AddDays(2))), at);

    private static AccountUsage Account(double fiveHour, double sevenDay) =>
        new(new UsageGauge(fiveHour, Now.AddHours(4)), new UsageGauge(sevenDay, Now.AddDays(6)));

    [Fact]
    public void Account_wins_over_a_newer_status_line()
    {
        var tracker = new UsageTracker();
        tracker.UpdateAccount(Account(2, 0), Now);
        tracker.Update(StaleStatusLine(Now.AddSeconds(30)));

        var current = tracker.Current(Now.AddMinutes(1))!;
        Assert.Equal(UsageSource.Account, current.Source);
        Assert.Equal(2, current.FiveHour!.Percent);
        Assert.Equal(0, current.SevenDay!.Percent);
    }

    [Fact]
    public void Status_line_is_used_until_the_account_is_read()
    {
        var tracker = new UsageTracker();
        tracker.Update(StaleStatusLine(Now.AddMinutes(-5)));
        Assert.Equal(UsageSource.StatusLine, tracker.Current(Now)!.Source);
        Assert.Equal(Now.AddMinutes(-5), tracker.Current(Now)!.At);

        tracker.UpdateAccount(Account(2, 0), Now);
        Assert.Equal(UsageSource.Account, tracker.Current(Now)!.Source);
    }

    [Fact]
    public void Stale_account_gives_way_to_a_newer_status_line()
    {
        var tracker = new UsageTracker();
        tracker.UpdateAccount(Account(2, 0), Now);
        var later = Now + UsageTracker.AccountFreshness + TimeSpan.FromMinutes(1);
        tracker.Update(StaleStatusLine(later));
        Assert.Equal(UsageSource.StatusLine, tracker.Current(later)!.Source);
    }

    [Fact]
    public void Passed_reset_drops_to_zero_whatever_the_source()
    {
        var tracker = new UsageTracker();
        tracker.UpdateAccount(new AccountUsage(new UsageGauge(80, Now.AddMinutes(-1)), new UsageGauge(40, null)), Now);
        Assert.Equal(new UsageGauge(0, null), tracker.Current(Now)?.FiveHour);
        Assert.Equal(new UsageGauge(40, null), tracker.Current(Now)?.SevenDay);

        var relay = new UsageTracker();
        relay.Update(StaleStatusLine(Now.Date.AddHours(14).AddMinutes(48)));
        Assert.Equal(new UsageGauge(0, null), relay.Current(Now.Date.AddHours(17).AddMinutes(1))?.FiveHour);
    }

    [Fact]
    public void Each_account_reading_is_signalled_but_an_older_one_is_ignored()
    {
        var tracker = new UsageTracker();
        var changes = 0;
        tracker.Changed += (_, _) => changes++;
        tracker.UpdateAccount(Account(2, 0), Now);
        tracker.UpdateAccount(Account(2, 0), Now.AddMinutes(1));
        tracker.UpdateAccount(Account(50, 50), Now.AddSeconds(30));
        Assert.Equal(2, changes);
        Assert.Equal(2, tracker.Current(Now)!.FiveHour!.Percent);
    }

    [Fact]
    public void Tooltip_gives_the_reading_time_and_the_fallback_source()
    {
        var now = new DateTimeOffset(2026, 11, 13, 15, 47, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 13)));
        var tracker = new UsageTracker();
        using var bar = new UsageBarViewModel(tracker, () => now);
        Assert.Equal("", bar.ToolTipText);

        tracker.Update(new StatusReading(new StatusLineData(null, null, new UsageWindow(56, now.AddHours(1)), null), now.AddMinutes(-59)));
        Assert.Contains("14:48", bar.ToolTipText);
        Assert.Contains("Claude Code", bar.ToolTipText);

        tracker.UpdateAccount(new AccountUsage(new UsageGauge(2, now.AddHours(5)), new UsageGauge(0, null)), now);
        Assert.Contains("15:47", bar.ToolTipText);
        Assert.DoesNotContain("Claude Code", bar.ToolTipText);
        Assert.Equal(2, bar.FiveHour.Percent);
        Assert.True(bar.SevenDay.IsVisible);
    }

    [Fact]
    public void Extra_providers_overflow_but_alerts_keep_their_chip()
    {
        static ProviderUsageViewModel Provider(double percent)
        {
            var gauge = new UsageGaugeViewModel("5 h");
            gauge.Update(new UsageGauge(percent, null), Now);
            return new(HAICtor.Core.Model.SessionProvider.Mistral, "P", () => "", gauge);
        }

        var (chips, overflow) = UsageBarViewModel.Split(new[] { 10.0, 20, 30, 40, 50 }.Select(Provider),
            HAICtor.Core.Model.SessionProvider.Claude);
        Assert.Equal([50.0, 40, 30], chips.Select(c => c.Percent));
        Assert.Equal(2, overflow.Count);

        (chips, overflow) = UsageBarViewModel.Split(new[] { 81.0, 85, 92, 95 }.Select(Provider),
            HAICtor.Core.Model.SessionProvider.Claude);
        Assert.Equal(4, chips.Count);
        Assert.Empty(overflow);
    }

    [Fact]
    public void Mistral_plan_gauge_shows_the_vibe_quota_with_its_renewal_date()
    {
        using var bar = new UsageBarViewModel(new UsageTracker(), () => Now);
        Assert.False(bar.MistralPlan.IsVisible);
        Assert.False(bar.IsVisible);

        bar.UpdateMistralPlan(new HAICtor.Core.Providers.Vibe.VibePlanUsage(12.5, new DateOnly(2027, 1, 1)));
        Assert.True(bar.IsVisible);
        Assert.Equal(12.5, bar.MistralPlan.Percent);
        Assert.Contains(new DateTime(2027, 1, 1).ToString("d", System.Globalization.CultureInfo.CurrentCulture), bar.MistralPlan.ResetText);

        // Session Claude affichée : Mistral en pastille ; session Mistral : en détail.
        Assert.Null(bar.Detailed);
        var chip = Assert.Single(bar.Chips);
        Assert.StartsWith("Mistral ", chip.ChipText);
        bar.ShownProvider = HAICtor.Core.Model.SessionProvider.Mistral;
        Assert.Same(chip, bar.Detailed);
        Assert.Empty(bar.Chips);

        bar.UpdateMistralPlan(null);
        Assert.False(bar.MistralPlan.IsVisible);
        Assert.Null(bar.Detailed);
    }
}
