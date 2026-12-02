using HAICtor.Core.Threading;

namespace HAICtor.Tests;

public class WakeableLoopTests
{
    [Fact]
    public async Task Wake_runs_the_next_step_without_waiting_for_the_delay()
    {
        var steps = new SemaphoreSlim(0);
        using var loop = new WakeableLoop(_ =>
        {
            steps.Release();
            return Task.FromResult(TimeSpan.FromMinutes(10));
        }, TimeSpan.FromSeconds(2));

        loop.Start();
        Assert.True(await steps.WaitAsync(TimeSpan.FromSeconds(5)));
        loop.Wake();
        Assert.True(await steps.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
