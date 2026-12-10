using HAICtor.Core.Accounts;

namespace HAICtor.Tests;

public class MistralAccountTests
{
    private sealed class FakeMistralAuth : IMistralAuth
    {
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
    public void NoMistralPart_WhenVibeIsNotInstalled()
    {
        using var model = new AccountsViewModel(new FakeClaudeAuthForMistral(), null, new FakeMistralAuth { IsAvailable = false });
        Assert.Null(model.Mistral);
        using var none = new AccountsViewModel(new FakeClaudeAuthForMistral(), null);
        Assert.Null(none.Mistral);
    }

    [Fact]
    public async Task Connect_ThenDisconnect_FollowsTheAccountState()
    {
        var auth = new FakeMistralAuth { Connected = false };
        var model = new MistralAccountViewModel(auth);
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
        var auth = new FakeMistralAuth { Connected = false, ConnectFailure = new IOException("navigateur fermé") };
        var model = new MistralAccountViewModel(auth);
        await model.CheckAsync();
        await model.ConnectAsync();
        Assert.False(model.IsConnected);
        Assert.Contains("navigateur fermé", model.StatusText);
        Assert.True(model.CanConnect);
    }

    /// <summary>Claude Code absent : seule la partie Mistral est en jeu.</summary>
    private sealed class FakeClaudeAuthForMistral : IClaudeAuth
    {
        public bool IsAvailable => false;

        public Task<ClaudeStatus?> GetStatusAsync(CancellationToken cancellation = default) => throw new InvalidOperationException();

        public Task LoginAsync(Action<string> onUrl, CancellationToken cancellation = default) => throw new InvalidOperationException();
    }
}
