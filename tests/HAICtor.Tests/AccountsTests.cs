using HAICtor.Core.Accounts;
using HAICtor.Core.Prerequisites;
using HAICtor.Core.Sessions;
using HAICtor.Core.Settings;
using HAICtor.Core.Sync;
using HAICtor.Core.Transcripts;

namespace HAICtor.Tests;

/// <summary>Connexions de Claude Code et de GitHub CLI : état lu sans fenêtre, connexion, message de connexion expirée.</summary>
public sealed class AccountsTests
{
    private const string LoggedOut = """{"loggedIn": false, "authMethod": "none", "apiProvider": "firstParty"}""";

    [Fact]
    public async Task DictationAccounts_ReadTheConnectionOncePerConfigFolder()
    {
        var runner = new FakeProcessRunner(_ => (0, """{"loggedIn": true, "authMethod": "api_key"}"""));
        var accounts = new DictationAccounts(variables => new ClaudeAuth(runner, @"C:\outils\claude.exe", @"C:\outils", variables));
        var config = new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = @"C:\cfg" };
        Assert.False(await accounts.AllowsDictationAsync(config));
        Assert.False(await accounts.AllowsDictationAsync(config));
        Assert.Null(await new DictationAccounts(variables => new ClaudeAuth(runner, null)).AllowsDictationAsync(config));
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task ClaudeAuth_ReadsStatus_AndLogsInThroughClaudeCode()
    {
        var claudeAi = ClaudeAuth.ParseStatus("""{"loggedIn": true, "authMethod": "claude.ai"}""")!;
        Assert.Equal(new ClaudeStatus(true, AuthMethod: "claude.ai"), claudeAi);
        Assert.True(claudeAi.AllowsDictation);
        Assert.False(ClaudeAuth.ParseStatus("""{"loggedIn": true, "authMethod": "api_key"}""")!.AllowsDictation);
        Assert.Equal(new ClaudeStatus(true, "jean@exemple.fr", "Max 5x"), ClaudeAuth.ParseStatus(
            """{"loggedIn": true, "email": "jean@exemple.fr", "subscriptionType": "max", "planTier": "max_5x"}"""));
        Assert.Equal(new ClaudeStatus(true, null, "Pro"), ClaudeAuth.ParseStatus("""{"loggedIn": true, "subscriptionType": "pro"}"""));
        Assert.Equal(new ClaudeStatus(false, AuthMethod: "none"), ClaudeAuth.ParseStatus("Warning\n" + LoggedOut));
        Assert.Null(ClaudeAuth.ParseStatus("error: unknown option '--json'"));

        var runner = new FakeProcessRunner(request => request.Arguments.StartsWith("auth login", StringComparison.Ordinal)
            ? (0, "Opening browser to sign in...\nhttps://claude.ai/oauth/authorize?code=true\nLogin successful.")
            : (1, LoggedOut));
        var auth = new ClaudeAuth(runner, @"C:\outils\claude.exe", @"C:\outils", new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = @"C:\cfg" });
        Assert.Equal(new ClaudeStatus(false, AuthMethod: "none"), await auth.GetStatusAsync());
        var urls = new List<string>();
        await auth.LoginAsync(urls.Add);

        Assert.Equal(["https://claude.ai/oauth/authorize?code=true"], urls);
        Assert.Equal(["auth status --json", "auth login --claudeai"], runner.Requests.Select(r => r.Arguments));
        Assert.All(runner.Requests, r => Assert.Equal(@"C:\cfg", r.Variables!["CLAUDE_CONFIG_DIR"]));

        var failing = new ClaudeAuth(new FakeProcessRunner(_ => (1, "OAuth error")), @"C:\outils\claude.exe");
        Assert.Equal("OAuth error", (await Assert.ThrowsAsync<ClaudeAuthException>(() => failing.LoginAsync(_ => { }))).Message);
    }

    [Fact]
    public async Task ViewModel_OffersMissingConnections_AndConnectsClaude()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        using var temp = new TempDirectory();
        var loggedIn = false;
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.StartsWith("auth login", StringComparison.Ordinal))
                loggedIn = true;
            return loggedIn ? (0, """{"loggedIn": true, "email": "jean@exemple.fr", "planTier": "max_5x"}""") : (1, LoggedOut);
        });
        var cli = new FakeGitHubCli();
        using var sync = new ConfigSyncViewModel(cli, _ => new FolderRepository(Path.Combine(temp.Path, "repo")), Path.Combine(temp.Path, "claude"),
            Path.Combine(temp.Path, "sync"), () => SharedAppSettings.Export(new AppSettings()), _ => true, null, TimeSpan.FromMinutes(1));
        var model = new AccountsViewModel(new ClaudeAuth(runner, @"C:\outils\claude.exe"), sync);

        var check = model.CheckAsync();
        await sync.StartAsync();
        Assert.True(await check);
        Assert.True(model.NeedsClaude);
        Assert.True(model.NeedsGitHub);

        Assert.True(await model.ConnectClaudeAsync());
        Assert.False(model.NeedsClaude);
        Assert.False(model.CanConnectClaude);
        Assert.Contains("jean@exemple.fr (Max 5x)", model.ClaudeStatusText);
        await sync.ConnectAsync();
        Assert.False(model.NeedsGitHub);

        // Claude Code absent, état illisible : rien n'est proposé.
        Assert.False(await new AccountsViewModel(new ClaudeAuth(runner, null), null).CheckAsync());
        Assert.False(await new AccountsViewModel(new ClaudeAuth(new FakeProcessRunner(_ => (1, "?")), @"C:\outils\claude.exe"), null).CheckAsync());
    }

    [Fact]
    public async Task Claude_Disconnects_AndKeepsTheMessageOfAFailure()
    {
        var loggedIn = true;
        var failing = true;
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments == "auth logout")
            {
                if (failing)
                    return (1, "fichier verrouillé");
                loggedIn = false;
            }
            return loggedIn ? (0, """{"loggedIn": true}""") : (1, LoggedOut);
        });
        using var model = new AccountsViewModel(new ClaudeAuth(runner, @"C:\outils\claude.exe"), null);
        var disconnected = 0;
        model.ClaudeDisconnected += (_, _) => disconnected++;
        await model.CheckClaudeAsync();
        Assert.True(model.CanDisconnectClaude);

        await model.DisconnectClaudeAsync();
        Assert.Contains("fichier verrouillé", model.ClaudeStatusText);
        Assert.Equal((true, 0), (model.CanDisconnectClaude, disconnected));

        failing = false;
        await model.DisconnectClaudeAsync();
        Assert.Equal((false, true, 1), (model.CanDisconnectClaude, model.CanConnectClaude, disconnected));
    }

    [Fact]
    public void ExpiredLogin_ShowsTheBanner_UntilClaudeAnswers()
    {
        var transcript = new SessionTranscript();
        transcript.Apply("""{"type":"user","timestamp":"2026-11-13T10:00:00Z","message":{"role":"user","content":"Bonjour"}}""");
        transcript.Apply("""{"type":"assistant","timestamp":"2026-11-13T10:00:01Z","error":"authentication_failed","isApiErrorMessage":true,"message":{"model":"<synthetic>","content":[{"type":"text","text":"Login expired · Please run /login"}]}}""");
        var expired = transcript.Snapshot();
        Assert.True(expired.LoginRequired);
        Assert.Equal(HAICtor.Core.Model.SessionState.Finished, expired.State);

        var controls = new SessionControls(new NoConsole(), new SessionOptions());
        var requests = 0;
        controls.LoginRequested += (_, _) => requests++;
        controls.SyncLogin(expired.LoginRequired, expired.StateAt);
        Assert.True(controls.LoginRequired);
        controls.LoginCommand.Execute(null);
        Assert.Equal(1, requests);

        // Connexion faite : la même erreur relue ne rappelle pas le bandeau.
        controls.ReportLoggedIn(DateTimeOffset.Parse("2026-11-13T10:01:00Z"));
        controls.SyncLogin(expired.LoginRequired, expired.StateAt);
        Assert.False(controls.LoginRequired);

        transcript.Apply("""{"type":"assistant","timestamp":"2026-11-13T10:02:00Z","message":{"model":"claude-opus-5-5","stop_reason":"end_turn","content":[{"type":"text","text":"Bonjour"}]}}""");
        Assert.False(transcript.Snapshot().LoginRequired);

        // Message du terminal au démarrage, en deux morceaux et avec des séquences d'échappement.
        var prompt = new LoginPrompt();
        Assert.False(prompt.Feed("\u001b[38;5;174mNot\u001b[1Clogged"));
        Assert.True(prompt.Feed(" in\u001b[39m · Run /login"));
        controls.ReportLoginRequired(DateTimeOffset.Parse("2026-11-13T10:03:00Z"));
        controls.SyncLogin(false, DateTimeOffset.Parse("2026-11-13T10:02:00Z"));
        Assert.True(controls.LoginRequired);
        controls.SyncLogin(false, DateTimeOffset.Parse("2026-11-13T10:04:00Z"));
        Assert.False(controls.LoginRequired);

        var stopped = new LoginPrompt();
        stopped.Stop();
        Assert.False(stopped.Feed("Login expired · Please run /login"));
    }

    private sealed class NoConsole : ISessionConsole
    {
        public Task SendTextAsync(string text, bool submit) => Task.CompletedTask;
    }
}
