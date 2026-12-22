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

    [Fact]
    public async Task Step_longer_than_the_stop_wait_ends_without_error_after_dispose()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = 0;
        var loop = new WakeableLoop(async cancellation =>
        {
            Interlocked.Increment(ref steps);
            started.TrySetResult();
            await release.Task;
            try
            {
                // Signal d'arrêt encore utilisable : il lèverait ObjectDisposedException s'il avait été libéré.
                ended.TrySetResult(cancellation.WaitHandle.WaitOne(0));
            }
            catch (Exception exception)
            {
                ended.TrySetException(exception);
            }
            return TimeSpan.Zero;
        }, TimeSpan.FromMilliseconds(20));

        loop.Start();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        loop.Dispose();
        loop.Dispose();
        loop.Wake();
        loop.Start();
        release.SetResult();

        Assert.True(await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);
        Assert.Equal(1, steps);
    }
}
