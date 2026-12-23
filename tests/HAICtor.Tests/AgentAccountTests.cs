using HAICtor.Core.Accounts;
using HAICtor.Core.Model;

namespace HAICtor.Tests;

public class AgentAccountTests
{
    private sealed class FakeAgentAuth : IAgentAuth
    {
        public SessionProvider Provider => SessionProvider.Codex;

        public string AgentName => "Codex";

        public string AccountName => "ChatGPT";

        public bool IsAvailable { get; init; } = true;

        public bool? Connected { get; set; }

        public Exception? ConnectFailure { get; init; }

        public Task<bool?> GetStatusAsync() => Task.FromResult(Connected);

        public Task ConnectAsync(CancellationToken cancellation)
        {
            if (ConnectFailure is not null)
                throw ConnectFailure;
            Connected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync()
        {
            Connected = false;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void NoAccount_WhenTheAgentIsNotInstalled()
    {
        using var model = new AccountsViewModel(new NoClaudeAuth(), null, new FakeAgentAuth { IsAvailable = false });
        Assert.Empty(model.Agents);
        using var installed = new AccountsViewModel(new NoClaudeAuth(), null, new FakeAgentAuth());
        Assert.Single(installed.Agents);
    }

    [Fact]
    public async Task Connect_ThenDisconnect_FollowsTheAccountState()
    {
        var auth = new FakeAgentAuth { Connected = false };
        var model = new AgentAccountViewModel(auth);
        await model.CheckAsync();
        Assert.True(model.CanConnect);
        Assert.False(model.CanDisconnect);

        await model.ConnectAsync();
        Assert.True(model.IsConnected);
        Assert.False(model.CanConnect);
        Assert.True(model.CanDisconnect);

        await model.DisconnectAsync();
        Assert.False(model.IsConnected);
        Assert.True(model.CanConnect);
    }

    [Fact]
    public async Task ConnectFailure_KeepsTheMessage()
    {
        var auth = new FakeAgentAuth { Connected = false, ConnectFailure = new IOException("navigateur fermé") };
        var model = new AgentAccountViewModel(auth);
        await model.CheckAsync();
        await model.ConnectAsync();
        Assert.False(model.IsConnected);
        Assert.Contains("navigateur fermé", model.StatusText);
        Assert.True(model.CanConnect);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    public async Task Startup_AsksForAnAccount_OnlyWhenNoAgentIsConnected(bool? codex, bool asked)
    {
        // Claude Code installé mais pas connecté, puis absent : le compte de l'autre agent suffit.
        var loggedOut = new ClaudeAuth(new FakeProcessRunner(_ => (1, """{"loggedIn": false}""")), @"C:\outils\claude.exe");
        foreach (var claude in new IClaudeAuth[] { loggedOut, new NoClaudeAuth() })
        {
            using var model = new AccountsViewModel(claude, null, new FakeAgentAuth { Connected = codex });
            Assert.Equal(asked, await model.CheckAsync());
            Assert.Equal(asked && claude.IsAvailable, model.NeedsClaude);
        }
    }

    /// <summary>Claude Code absent : seul le compte de l'agent est en jeu.</summary>
    internal sealed class NoClaudeAuth : IClaudeAuth
    {
        public bool IsAvailable => false;

        public Task<ClaudeStatus?> GetStatusAsync(CancellationToken cancellation = default) => throw new InvalidOperationException();

        public Task LoginAsync(Action<string> onUrl, CancellationToken cancellation = default) => throw new InvalidOperationException();

        public Task LogoutAsync(CancellationToken cancellation = default) => throw new InvalidOperationException();
    }
}
