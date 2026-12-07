using GvRv.Core.Services;
using Xunit;

namespace GvRv.Tests;

public class SharedTaskRunnerTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task SameKey_RunsWorkOnce_ForAllCallers()
    {
        var runner = new SharedTaskRunner();
        var release = new TaskCompletionSource();
        var runs = 0;
        Func<CancellationToken, Task> work = async _ =>
        {
            Interlocked.Increment(ref runs);
            await release.Task;
        };

        var first = runner.RunAsync("seg", work);
        var second = runner.RunAsync("seg", work);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Wait);

        Assert.Equal(1, runs);
        Assert.Equal(0, runner.RunningCount);
    }

    [Fact]
    public async Task DifferentKeys_RunSeparately()
    {
        var runner = new SharedTaskRunner();
        var runs = 0;
        Func<CancellationToken, Task> work = _ =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        };

        await Task.WhenAll(runner.RunAsync("a", work), runner.RunAsync("b", work)).WaitAsync(Wait);

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task OneCallerCancels_WorkContinuesForTheOther()
    {
        var runner = new SharedTaskRunner();
        var release = new TaskCompletionSource();
        var workToken = CancellationToken.None;
        Func<CancellationToken, Task> work = async ct =>
        {
            workToken = ct;
            await release.Task.WaitAsync(ct);
        };

        using var cancelFirst = new CancellationTokenSource();
        var first = runner.RunAsync("seg", work, cancelFirst.Token);
        var second = runner.RunAsync("seg", work);
        cancelFirst.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first).WaitAsync(Wait);
        Assert.False(workToken.IsCancellationRequested);

        release.SetResult();
        await second.WaitAsync(Wait);
    }

    [Fact]
    public async Task AllCallersCancel_CancelsWork_AndNextCallerStartsAgain()
    {
        var runner = new SharedTaskRunner();
        var workCancelled = new TaskCompletionSource();
        var runs = 0;
        Func<CancellationToken, Task> blocking = async ct =>
        {
            Interlocked.Increment(ref runs);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                workCancelled.TrySetResult();
            }
        };

        using var cts = new CancellationTokenSource();
        var only = runner.RunAsync("seg", blocking, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only).WaitAsync(Wait);
        await workCancelled.Task.WaitAsync(Wait);

        await runner.RunAsync("seg", _ =>
        {
            Interlocked.Increment(ref runs);
            return Task.CompletedTask;
        }).WaitAsync(Wait);

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task WorkFailure_ReachesEveryCaller()
    {
        var runner = new SharedTaskRunner();
        var release = new TaskCompletionSource();
        Func<CancellationToken, Task> failing = async _ =>
        {
            await release.Task;
            throw new InvalidOperationException("download failed");
        };

        var first = runner.RunAsync("seg", failing);
        var second = runner.RunAsync("seg", failing);
        release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => first).WaitAsync(Wait);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second).WaitAsync(Wait);
        Assert.Equal(0, runner.RunningCount);
    }
}
