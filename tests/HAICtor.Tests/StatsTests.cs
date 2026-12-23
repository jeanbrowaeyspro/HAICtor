using System.Net.Http;
using HAICtor.Core.Usage;
using HAICtor.Core.Activity;
using HAICtor.Core.Stats;
using HAICtor.Core.ViewModels;
using Microsoft.Data.Sqlite;

namespace HAICtor.Tests;

public sealed class ModelPricingTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    /// <summary>Tarifs en ligne retirés : ils valent pour toute l'application.</summary>
    public void Dispose()
    {
        ModelPricing.UseOnline(null);
        _temp.Dispose();
    }

    /// <summary>Extrait de la liste de LiteLLM : prix par token, autres fournisseurs, modèle sans prix.</summary>
    private const string OnlineList = """
        {"sample_spec":{"input_cost_per_token":0,"output_cost_per_token":0,"mode":"chat"},
         "claude-opus-6-1":{"input_cost_per_token":3e-06,"output_cost_per_token":1.5e-05,"cache_read_input_token_cost":1.5e-07,"litellm_provider":"anthropic"},
         "claude-opus-5-5":{"input_cost_per_token":3.5e-06,"output_cost_per_token":1.8e-05,"cache_read_input_token_cost":1e-07,"litellm_provider":"anthropic"},
         "mistral/mistral-9-flash":{"input_cost_per_token":2.1e-07,"output_cost_per_token":6e-07,"cache_read_input_token_cost":2.5e-08},
         "mistral/labs-gratuit":{"input_cost_per_token":0,"output_cost_per_token":0},
         "bedrock/claude-opus-6-1":{"input_cost_per_token":9e-06,"output_cost_per_token":9e-05}}
        """;

    private static Dictionary<string, ModelPrice>? Parse(string json) => ModelPriceClient.Parse(System.Text.Encoding.UTF8.GetBytes(json));

    [Theory]
    [InlineData("claude-opus-5-5", "Opus 5.5")]
    [InlineData("claude-opus-5-5[1m]", "Opus 5.5")]
    [InlineData("claude-opus-5", "Opus 5")]
    [InlineData("claude-haiku-4-5-20251001", "Haiku 4.5")]
    [InlineData("claude-sonnet-5-5", "Sonnet 5.5")]
    [InlineData("claude-opus-5-6", "Opus 5.6")]
    [InlineData("mistral-5-0-flash", "Mistral 5 Flash")]
    [InlineData("mistral-5-nano", "Mistral 5 Nano")]
    [InlineData("claude-sonnet-5-6[1m]", "Sonnet 5.6")]
    public void Find_matches_known_models(string model, string name) => Assert.Equal(name, ModelPricing.Find(model)?.DisplayName);

    [Theory]
    [InlineData("mistral-9-flash", "Mistral 9 Flash")]
    [InlineData("mistral-9-flash[1m]", "Mistral 9 Flash")]
    [InlineData("claude-opus-6-1", "Opus 6.1")]
    [InlineData("claude-opus-6-20270101", "Opus 6")]
    [InlineData("foo-20251001", "Foo")]
    public void DisplayName_derives_unknown_models(string model, string name) =>
        Assert.Equal(name, ModelPricing.DisplayName(model));

    [Theory]
    [InlineData("claude-opus-6-1")]
    [InlineData("<synthetic>")]
    [InlineData("")]
    public void Find_returns_null_for_unknown_models(string model) => Assert.Null(ModelPricing.Find(model));

    [Fact]
    public void Cost_applies_cache_and_fast_factors()
    {
        var price = ModelPricing.Find("claude-opus-5-5")!;
        var tokens = new TokenCounts(1_000_000, 1_000_000, 1_000_000, 1_000_000, 1_000_000, 0);
        // 4 + 0,20 + 5 + 8 + 20
        Assert.Equal(37.2, price.Cost(tokens), 6);
        Assert.Equal(74.4, price.Cost(tokens, fast: true), 6);
    }

    [Fact]
    public void Online_list_keeps_priced_claude_and_mistral_models()
    {
        var prices = Parse(OnlineList)!;

        Assert.Equal(["claude-opus-5-5", "claude-opus-6-1", "mistral-9-flash"], prices.Keys.Order());
        Assert.Equal(new ModelPrice("Opus 6.1", 3, 15, 0.15), prices["claude-opus-6-1"]);
        Assert.Equal(new ModelPrice("Mistral 9 Flash", 0.21, 0.6, 0.025), prices["mistral-9-flash"]);
        Assert.Null(Parse("{}"));
        Assert.Null(Parse("[]"));
        Assert.Null(Parse("pas du json"));
    }

    [Fact]
    public void Online_prices_come_first_and_built_in_ones_remain()
    {
        ModelPricing.UseOnline(Parse(OnlineList));

        Assert.Equal(3, ModelPricing.Find("claude-opus-6-1[1m]")!.Input);
        Assert.Equal(3.5, ModelPricing.Find("claude-opus-5-5-20260901")!.Input);
        Assert.Equal(5, ModelPricing.Find("claude-opus-5")!.Input);
        Assert.Null(ModelPricing.Find("inconnu"));
    }

    [Fact]
    public async Task Updater_reads_once_a_day_and_keeps_the_last_prices()
    {
        var file = Path.Combine(_temp.Path, "model-prices.json");
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        string? body = OnlineList;
        var handler = new FakeHttpHandler(_ => body is null ? new(System.Net.HttpStatusCode.ServiceUnavailable) : FakeHttpHandler.Json(body));
        using var http = new HttpClient(handler);
        using var updater = new ModelPriceUpdater(file, new ModelPriceClient(http), () => now);
        var changes = 0;
        updater.Changed += (_, _) => changes++;

        await updater.StepAsync(default);
        now += TimeSpan.FromHours(23);
        await updater.StepAsync(default);
        Assert.Equal((1, 1), (handler.Requests.Count, changes));

        // Hors ligne le lendemain : tarifs gardés, nouvel essai à la passe suivante.
        now += TimeSpan.FromHours(2);
        body = null;
        await updater.StepAsync(default);
        Assert.Equal(3, ModelPricing.Find("claude-opus-6-1")!.Input);

        // Modèle retiré de la liste : dernier tarif gardé, l'autre mis à jour.
        body = """{"claude-opus-5-5":{"input_cost_per_token":2e-06,"output_cost_per_token":1e-05}}""";
        await updater.StepAsync(default);
        Assert.Equal((3, 2), (handler.Requests.Count, changes));

        // Redémarrage : tarifs repris du fichier, sans nouvelle lecture.
        ModelPricing.UseOnline(null);
        using var restarted = new ModelPriceUpdater(file, new ModelPriceClient(http), () => now);
        restarted.LoadSaved();
        await restarted.StepAsync(default);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(new ModelPrice("Opus 5.5", 2, 10, 2), ModelPricing.Find("claude-opus-5-5"));
        Assert.Equal(new ModelPrice("Opus 6.1", 3, 15, 0.15), ModelPricing.Find("claude-opus-6-1"));
    }
}

public class TranscriptUsageReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Request(string effort) =>
        $$$$"""{"type":"api-request","sessionId":"s1","params":{"model":"claude-opus-5-5","output_config":{"effort":"{{{{effort}}}}"}}}""";

    private static string Assistant(string id, long output, string time = "2026-11-17T10:00:00Z", string speed = "standard") =>
        $$$$"""{"type":"assistant","sessionId":"s1","cwd":"C:\\Projet","timestamp":"{{{{time}}}}","message":{"id":"{{{{id}}}}","model":"claude-opus-5-5","usage":{"input_tokens":2,"cache_creation_input_tokens":30,"cache_read_input_tokens":100,"output_tokens":{{{{output}}}},"output_tokens_details":{"thinking_tokens":5},"cache_creation":{"ephemeral_1h_input_tokens":30,"ephemeral_5m_input_tokens":0},"speed":"{{{{speed}}}}"}}}""";

    private string Write(params string[] lines)
    {
        var path = Path.Combine(_temp.Path, "s1.jsonl");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    [Fact]
    public void Read_deduplicates_messages_and_takes_effort_from_previous_request()
    {
        var path = Write(Request("medium"), Assistant("msg_1", 10), Assistant("msg_1", 40), Request("high"), Assistant("msg_2", 7, speed: "fast"));

        var result = TranscriptUsageReader.Read(path, 0, null, "fallback");

        Assert.Equal(2, result.Records.Count);
        var first = result.Records.Single(r => r.MessageId == "msg_1");
        Assert.Equal(40, first.Tokens.Output);
        Assert.Equal("medium", first.Effort);
        Assert.Equal(30, first.Tokens.CacheWrite1h);
        Assert.Equal(5, first.Tokens.Thinking);
        var second = result.Records.Single(r => r.MessageId == "msg_2");
        Assert.Equal("high", second.Effort);
        Assert.True(second.Fast);
        Assert.Equal("high", result.Effort);
        Assert.Equal(@"C:\Projet", result.WorkingDirectory);
        Assert.Equal(new FileInfo(path).Length, result.Offset);
    }

    [Fact]
    public void Read_stops_at_last_complete_line_and_resumes_with_effort()
    {
        var path = Path.Combine(_temp.Path, "s1.jsonl");
        File.WriteAllText(path, Request("low") + "\n" + Assistant("msg_1", 1) + "\n" + "{\"type\":\"assist");

        var first = TranscriptUsageReader.Read(path, 0, null, "s1");
        File.AppendAllText(path, "ant\"}\n" + Assistant("msg_2", 3) + "\n");
        var second = TranscriptUsageReader.Read(path, first.Offset, first.Effort, "s1");

        Assert.Single(first.Records);
        Assert.Equal("msg_2", Assert.Single(second.Records).MessageId);
        Assert.Equal("low", second.Records[0].Effort);
    }

    [Fact]
    public void Read_ignores_unreadable_and_synthetic_lines()
    {
        var path = Write("not json", """{"type":"assistant","message":{"id":"x","model":"<synthetic>","usage":{}}}""", Assistant("msg_1", 1));

        Assert.Single(TranscriptUsageReader.Read(path, 0, null, "s1").Records);
    }

    [Fact]
    public void Read_with_texts_keeps_prompts_and_answers_but_not_tool_results_or_subagents()
    {
        var path = Write(
            """{"type":"user","timestamp":"2026-11-17T10:00:00Z","message":{"role":"user","content":"Corrige le défaut du convoyeur"}}""",
            """{"type":"user","timestamp":"2026-11-17T10:00:01Z","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"sortie convoyeur"}]}}""",
            """{"type":"assistant","timestamp":"2026-11-17T10:00:02Z","message":{"id":"m1","model":"claude-opus-5-5","content":[{"type":"text","text":"Le convoyeur est corrigé."}],"usage":{"output_tokens":3}}}""",
            """{"type":"assistant","isSidechain":true,"timestamp":"2026-11-17T10:00:03Z","message":{"id":"m2","model":"claude-opus-5-5","content":[{"type":"text","text":"Texte de sous-agent"}],"usage":{"output_tokens":1}}}""");

        var texts = TranscriptUsageReader.Read(path, 0, null, "s1", withTexts: true).Texts!;

        Assert.Equal(["Corrige le défaut du convoyeur", "Le convoyeur est corrigé."], texts.Select(t => t.Text));
        Assert.True(texts[0].FromUser);
        Assert.False(texts[1].FromUser);
        Assert.Equal(0, texts[0].Offset);
        Assert.Null(TranscriptUsageReader.Read(path, 0, null, "s1").Texts);
    }
}

public class StatsDatabaseTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly StatsDatabase _database;

    public StatsDatabaseTests() => _database = new StatsDatabase(Path.Combine(_temp.Path, "stats.db"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private static UsageRecord Record(string id, string session, long output, DateTimeOffset at, string? agent = null, string? effort = "high") =>
        new(id, session, agent, at, "claude-opus-5-5", effort, new TokenCounts(1, 2, 3, 4, output, 0), false);

    private static readonly DateTimeOffset Day = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Save_keeps_one_row_per_message_with_highest_counts()
    {
        var state = new FileState(10, null, 10, DateTime.UtcNow);
        _database.Save("a", state, [Record("m1", "s1", 5, Day)], new SessionRow("s1", @"C:\P", null, "Titre"));
        _database.Save("b", state, [Record("m1", "s2", 9, Day), Record("m2", "s1", 1, Day, agent: "ag")]);

        var bySession = _database.Totals(UsageGrouping.Session);
        Assert.Equal(2, bySession.Single(r => r.Key == "s1").Responses);
        Assert.Equal(10, bySession.Single(r => r.Key == "s1").Tokens.Output);
        Assert.DoesNotContain(bySession, r => r.Key == "s2");
        Assert.Equal(state.Offset, _database.GetFile("a")!.Offset);
        Assert.Equal("Titre", _database.Sessions(["s1"])["s1"].Title);
        var byAgent = _database.Totals(UsageGrouping.Agent, sessionId: "s1");
        Assert.Equal(["", "ag"], byAgent.Select(r => r.Key).Order());
    }

    private static string VibeSummary(string id, string? root, long updated, long input, long cached, long output) => $$$"""
        {"summary_version":1,"entry":{"session":{"id":"{{{id}}}","rootSessionId":"{{{root ?? id}}}","title":"Titre Vibe","updatedAt":{{{updated}}},
        "tokenUsage":{"inputTokens":{{{input}}},"outputTokens":{{{output}}},"totalTokens":{{{input + output}}},"cachedInputTokens":{{{cached}}}}},
        "metadata":{"cwd":"C:\\P","active_model":"mistral-large-4-0","reasoning_effort":"medium"} } }
        """;

    [Fact]
    public void Vibe_summary_is_recorded_as_the_increase_of_its_running_total()
    {
        var path = Path.Combine(_temp.Path, "listing-summary.json");
        File.WriteAllText(path, VibeSummary("v1", null, 1_797_327_000_000, 100, 60, 5));
        var first = VibeUsageReader.Read(path)!;
        Assert.Equal(new TokenCounts(40, 60, 0, 0, 5, 0), first.Total);
        Assert.False(first.IsSubagent);
        _database.Save(path, new FileState(0, null, 1, DateTime.UtcNow), [first.Since(_database.TokensWithPrefix(first.RecordPrefix))!]);

        File.WriteAllText(path, VibeSummary("v1", null, 1_797_327_060_000, 250, 160, 12));
        var second = VibeUsageReader.Read(path)!;
        var added = second.Since(_database.TokensWithPrefix(second.RecordPrefix))!;
        Assert.Equal(new TokenCounts(50, 100, 0, 0, 7, 0), added.Tokens);
        Assert.Equal("v1", added.SessionId);
        Assert.Equal("mistral-large-4-0", added.Model);
        _database.Save(path, new FileState(0, null, 2, DateTime.UtcNow), [added]);

        Assert.Null(second.Since(_database.TokensWithPrefix(second.RecordPrefix)));
        Assert.Equal(new TokenCounts(90, 160, 0, 0, 12, 0), _database.TokensWithPrefix(VibeUsageReader.RecordPrefix("v1")));
        Assert.Equal(TokenCounts.Zero, _database.TokensWithPrefix(VibeUsageReader.RecordPrefix("v")));
    }

    [Fact]
    public void Vibe_subagent_is_counted_in_its_root_session()
    {
        var path = Path.Combine(_temp.Path, "listing-summary.json");
        File.WriteAllText(path, VibeSummary("sub", "root", 1_797_327_000_000, 10, 0, 1));
        var record = VibeUsageReader.Read(path)!.Since(TokenCounts.Zero)!;
        Assert.Equal("root", record.SessionId);
        Assert.Equal("sub", record.AgentId);
    }

    [Fact]
    public void Totals_filter_by_time_and_group_by_working_directory()
    {
        var state = new FileState(0, null, 0, DateTime.UtcNow);
        _database.Save("a", state, [Record("m1", "s1", 5, Day), Record("m2", "s1", 5, Day.AddDays(2))], new SessionRow("s1", @"C:\P", null, null));

        var rows = _database.Totals(UsageGrouping.WorkingDirectory, Day.AddDays(-1), Day.AddDays(1));

        Assert.Equal(@"C:\P", Assert.Single(rows).Key);
        Assert.Equal(1, rows[0].Responses);
        Assert.True(_database.Cost(Day.AddDays(-1), Day.AddDays(3)) > 0);
    }

    [Fact]
    public void Costs_gives_each_period_the_cost_of_its_responses()
    {
        _database.Save("a", new FileState(0, null, 0, DateTime.UtcNow), [Record("m1", "s1", 5, Day), Record("m2", "s1", 7, Day.AddHours(3)), Record("m3", "s1", 9, Day.AddDays(2))]);

        var costs = _database.Costs([(Day.AddHours(-1), Day.AddHours(1)), (Day, Day.AddDays(1)), (Day.AddDays(5), Day.AddDays(6))]);

        Assert.Equal(_database.Cost(Day.AddHours(-1), Day.AddHours(1)), costs[0]);
        Assert.Equal(_database.Cost(Day, Day.AddDays(1)), costs[1]);
        Assert.True(costs[1] > costs[0]);
        Assert.Equal(0, costs[2]);
    }

    [Fact]
    public void CompactGauges_keeps_one_reading_per_hour_after_thirty_days()
    {
        var old = Day.AddDays(-40);
        for (var minute = 0; minute < 120; minute += 10)
            _database.AddGauge(GaugeKind.FiveHour, new GaugeReading(old.AddMinutes(minute), minute, null));
        _database.AddGauge(GaugeKind.FiveHour, new GaugeReading(Day.AddMinutes(-5), 1, null));
        _database.AddGauge(GaugeKind.FiveHour, new GaugeReading(Day.AddMinutes(-4), 2, null));

        _database.CompactGauges(Day);

        var readings = _database.Gauges(GaugeKind.FiveHour, old.AddDays(-1), Day);
        Assert.Equal([50, 110, 1, 2], readings.Select(r => r.Percent));
    }

    private static ConversationText Text(long offset, int minutes, string text) => new(offset, Day.AddMinutes(minutes), true, text);

    [Fact]
    public void SearchTexts_finds_word_starts_without_accents_once_per_session_with_latest_excerpt()
    {
        var state = new FileState(0, null, 0, DateTime.UtcNow);
        _database.Save("a", state, [], new SessionRow("s1", null, null, null),
            texts: [Text(0, 0, "Réglage du convoyeur\navant"), Text(10, 5, "Le CONVOYEUR repart")]);
        _database.Save("b", state, [], new SessionRow("s2", null, null, null), texts: [Text(0, 1, "Défaut du convoyeur aval")]);
        // Même ligne relue : pas de doublon.
        _database.Save("a", state, [], new SessionRow("s1", null, null, null), texts: [Text(10, 5, "Le CONVOYEUR repart")]);

        var hits = _database.SearchTexts("reglage conv");
        Assert.Equal("s1", Assert.Single(hits).SessionId);
        Assert.Equal("Réglage du convoyeur avant", hits[0].Excerpt);

        hits = _database.SearchTexts("convoyeur");
        Assert.Equal(["s1", "s2"], hits.Select(h => h.SessionId));
        Assert.Equal("Le CONVOYEUR repart", hits[0].Excerpt);
        Assert.Empty(_database.SearchTexts("onvoyeur"));
        Assert.Empty(_database.SearchTexts("\" * ("));
    }

    [Fact]
    public void Save_restarted_replaces_the_texts_of_the_file()
    {
        var state = new FileState(0, null, 0, DateTime.UtcNow);
        _database.Save("a", state, [], new SessionRow("s1", null, null, null), texts: [Text(0, 0, "ancien texte")]);

        _database.Save("a", state, [], new SessionRow("s1", null, null, null), texts: [Text(0, 1, "nouveau texte")], restarted: true);

        Assert.Empty(_database.SearchTexts("ancien"));
        Assert.Single(_database.SearchTexts("nouveau"));
    }

    [Fact]
    public void Opening_a_database_without_texts_rereads_every_file()
    {
        var path = Path.Combine(_temp.Path, "old.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE files(path TEXT PRIMARY KEY, offset INTEGER, effort TEXT, length INTEGER, write_time INTEGER); INSERT INTO files VALUES('a', 5, null, 5, 0)";
            command.ExecuteNonQuery();
        }

        Assert.Null(new StatsDatabase(path).GetFile("a"));
        var database = new StatsDatabase(path);
        database.Save("a", new FileState(5, null, 5, DateTime.UtcNow), []);
        Assert.NotNull(new StatsDatabase(path).GetFile("a"));
    }
}

public class StatsIndexerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string? _vibeHome;
    private readonly string? _codexHome;

    public StatsIndexerTests()
    {
        // VIBE_HOME vers un dossier vide : les sessions Vibe réelles du poste ne sont pas lues. Idem pour Codex.
        _codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        Environment.SetEnvironmentVariable("CODEX_HOME", Path.Combine(_temp.Path, "codex"));
        _vibeHome = Environment.GetEnvironmentVariable("VIBE_HOME");
        Environment.SetEnvironmentVariable("VIBE_HOME", Path.Combine(_temp.Path, "vibe"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("VIBE_HOME", _vibeHome);
        Environment.SetEnvironmentVariable("CODEX_HOME", _codexHome);
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    [Fact]
    public void ScanOnce_counts_codex_answers_once_and_attaches_subagents_to_their_thread()
    {
        var folder = Path.Combine(_temp.Path, "codex", "sessions", "2026", "12", "23");
        var archived = Path.Combine(_temp.Path, "codex", "archived_sessions");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(archived);
        static string Meta(string id, string extra) =>
            """{"type":"session_meta","payload":{"id":"ID","cwd":"C:\\P"EXTRA}}""".Replace("ID", id).Replace("EXTRA", extra) + "\n";
        const string turn = """{"type":"turn_context","payload":{"model":"gpt-6.3-astra","effort":"high"}}""" + "\n";
        const string tokens = """{"timestamp":"2026-12-23T20:00:00Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"total_tokens":110},"last_token_usage":{"input_tokens":100,"cached_input_tokens":60,"output_tokens":10,"reasoning_output_tokens":4}}}}""" + "\n";
        var main = Path.Combine(folder, "rollout-a.jsonl");
        File.WriteAllText(main, Meta("t1", "") + turn + tokens + tokens);
        File.WriteAllText(Path.Combine(folder, "rollout-b.jsonl"), Meta("t2", ""","parent_thread_id":"t1","thread_source":"guardian_review" """) + turn + tokens);
        var database = new StatsDatabase(Path.Combine(_temp.Path, "stats.db"));
        var indexer = new StatsIndexer(database, () => []);

        Assert.Equal(2, indexer.ScanOnce());
        File.Move(main, Path.Combine(archived, "rollout-a.jsonl"));
        indexer.ScanOnce();

        var rows = database.Totals(UsageGrouping.Agent, sessionId: "t1");
        Assert.Equal(new TokenCounts(40, 60, 0, 0, 10, 4), rows.Single(r => r.Key == "").Tokens);
        Assert.Equal("guardian_review", database.AgentTypes("t1")["t2"]);
        Assert.Equal("GPT 6.3 Astra", ModelPricing.DisplayName(rows[0].Model));
    }

    [Fact]
    public void ScanOnce_indexes_sessions_and_subagents_and_reads_only_new_lines()
    {
        var config = Path.Combine(_temp.Path, "config");
        var folder = Path.Combine(config, "projects", "C--P");
        var session = Guid.NewGuid().ToString();
        Directory.CreateDirectory(Path.Combine(folder, session, "subagents"));
        var main = Path.Combine(folder, session + ".jsonl");
        File.WriteAllText(main, """{"type":"assistant","cwd":"C:\\P","message":{"id":"m1","model":"claude-opus-5-5","usage":{"output_tokens":3}}}""" + "\n");
        var agent = Path.Combine(folder, session, "subagents", "agent-a1.jsonl");
        File.WriteAllText(agent, """{"type":"assistant","message":{"id":"m2","model":"claude-sonnet-5-5","usage":{"output_tokens":4}}}""" + "\n");
        File.WriteAllText(Path.ChangeExtension(agent, null) + ".meta.json", """{"agentType":"Explore"}""");
        var database = new StatsDatabase(Path.Combine(_temp.Path, "stats.db"));
        var indexer = new StatsIndexer(database, () => [config]);

        Assert.Equal(2, indexer.ScanOnce());
        Assert.Equal(0, indexer.ScanOnce());
        File.AppendAllText(main, """{"type":"assistant","message":{"id":"m3","model":"claude-opus-5-5","usage":{"output_tokens":1}}}""" + "\n");
        Assert.Equal(1, indexer.ScanOnce());

        var rows = database.Totals(UsageGrouping.Agent, sessionId: session);
        Assert.Equal(4, rows.Single(r => r.Key == "a1").Tokens.Output);
        Assert.Equal("Explore", database.AgentTypes(session)["a1"]);
        Assert.Equal(@"C:\P", database.Sessions([session])[session].WorkingDirectory);
    }
}

public class LimitEstimatorTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 17, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DollarsPerPercent_divides_cost_by_rise_over_periods()
    {
        var reset1 = Start.AddHours(5);
        var reset2 = Start.AddHours(10);
        GaugeReading[] readings =
        [
            new(Start, 0, reset1), new(Start.AddHours(1), 10, reset1),
            new(Start.AddHours(5).AddMinutes(1), 0, reset2), new(Start.AddHours(6), 30, reset2),
        ];

        var perPercent = LimitEstimator.DollarsPerPercent(GaugeKind.FiveHour, readings, periods => [.. periods.Select(period => (period.To - period.From).TotalHours * 2)]);

        // 2 $ pour 10 points, puis 2 $ pour 30 points (environ 59 min).
        Assert.Equal((2 + 59.0 / 60 * 2) / 40, perPercent!.Value, 3);
    }

    [Fact]
    public void Forecast_extrapolates_last_half_hour_and_hides_after_reset()
    {
        var now = Start.AddMinutes(30);
        var span = TimeSpan.FromMinutes(30);
        GaugeReading[] Readings(DateTimeOffset reset) => [new(Start, 40, reset), new(now, 50, reset)];

        // 10 points en 30 min : les 50 restants en 150 min.
        Assert.Equal(Start.AddMinutes(180), LimitEstimator.Forecast(Readings(Start.AddHours(4)), now, span));
        Assert.Null(LimitEstimator.Forecast(Readings(Start.AddHours(2)), now, span));
    }

    [Fact]
    public void Forecast_only_counts_readings_since_the_last_reset()
    {
        var reset = Start.AddHours(5);
        GaugeReading[] readings =
        [
            new(Start, 1, Start.AddMinutes(5)), new(Start.AddMinutes(10), 20, reset), new(Start.AddMinutes(30), 40, reset),
        ];

        // 20 points en 20 min depuis la remise à zéro : les 60 restants en 60 min.
        Assert.Equal(Start.AddMinutes(90), LimitEstimator.Forecast(readings, Start.AddMinutes(30), LimitEstimator.ForecastSpan));
    }

    [Fact]
    public async Task Usage_bar_shows_when_the_limit_will_be_reached()
    {
        using var temp = new TempDirectory();
        var database = new StatsDatabase(Path.Combine(temp.Path, "stats.db"));
        var now = Start.AddMinutes(30);
        var reset = Start.AddHours(4);
        database.AddGauge(GaugeKind.FiveHour, new GaugeReading(Start, 40, reset));
        database.AddGauge(GaugeKind.FiveHour, new GaugeReading(now, 50, reset));
        var tracker = new UsageTracker();
        var estimates = new UsageEstimates(database, tracker, () => now);
        using var bar = new UsageBarViewModel(tracker, () => now, estimates);
        tracker.UpdateAccount(new AccountUsage(new UsageGauge(50, reset), new UsageGauge(10, Start.AddDays(3))), now);
        Assert.Equal("", bar.FiveHour.ReachedText);

        // Aucune réponse comptée : pas d'estimation en dollars, la prévision s'affiche quand même.
        await estimates.RefreshAsync();
        Assert.Null(estimates.FiveHour);
        Assert.Contains(UsageGaugeViewModel.TimeText(Start.AddMinutes(180), now), bar.FiveHour.ReachedText);
        Assert.Equal("", bar.SevenDay.ReachedText);

        // Heure passée sans nouvelle prévision : plus rien.
        now = Start.AddMinutes(181);
        bar.Refresh();
        Assert.Equal("", bar.FiveHour.ReachedText);
    }
}
