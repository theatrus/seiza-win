using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class StretchPreviewSchedulerTests
{
    [Theory]
    [InlineData(15, 16, 0)]
    [InlineData(40, 16, 40)]
    [InlineData(15, 4, 45)]
    [InlineData(40, 2, 60)]
    [InlineData(1200, 2, 75)]
    public void RestTracksRenderCostAndIsBounded(int renderMs, int processors, int expected) =>
        Assert.Equal(expected, StretchPreviewScheduler.RestMilliseconds(renderMs, processors));

    [Fact]
    public async Task ReleaseDuringRenderFlushesOnlyLatestEdit()
    {
        var scheduler = new StretchPreviewScheduler();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<int>();
        Task first = scheduler.ScheduleAsync(false, _ => release.Task);
        await scheduler.ScheduleAsync(false, _ => { seen.Add(1); return Task.CompletedTask; });
        await scheduler.ScheduleAsync(false, _ => { seen.Add(2); return Task.CompletedTask; });
        scheduler.FinishDrag();
        Assert.Empty(seen);
        release.SetResult();
        await first;
        Assert.Equal([2], seen);
    }

    [Fact]
    public async Task DragStartsImmediatelyAndRendersOnlyLatestPendingEdit()
    {
        var scheduler = new StretchPreviewScheduler();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<int>();
        Task first = scheduler.ScheduleAsync(false, async token =>
        {
            seen.Add(0);
            await release.Task;
            token.ThrowIfCancellationRequested();
        });
        Assert.Equal([0], seen);
        for (int i = 1; i <= 100; i++)
        {
            int value = i;
            await scheduler.ScheduleAsync(false, _ =>
            {
                seen.Add(value);
                return Task.CompletedTask;
            });
        }
        Assert.Equal([0], seen);
        release.SetResult();
        await first;
        Assert.Equal([0, 100], seen);
    }

    [Fact]
    public async Task CancellingDropsPendingAndDoesNotLeakIntoNextSession()
    {
        var scheduler = new StretchPreviewScheduler();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken active = default;
        Task old = scheduler.ScheduleAsync(false, token =>
        {
            active = token;
            return release.Task;
        });
        bool stale = false;
        await scheduler.ScheduleAsync(false, _ => { stale = true; return Task.CompletedTask; });
        scheduler.Cancel();
        Assert.True(active.IsCancellationRequested);
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task restarted = scheduler.ScheduleAsync(false, _ => next.Task);
        bool latest = false;
        await scheduler.ScheduleAsync(false, _ => { latest = true; return Task.CompletedTask; });
        release.SetResult();
        await old;
        Assert.False(latest);
        next.SetResult();
        await restarted;
        Assert.True(latest);
        Assert.False(stale);
    }

    [Fact]
    public async Task SwitchingModesCancelsActiveStretchAndSupersededExpensiveDraft()
    {
        var scheduler = new StretchPreviewScheduler();
        CancellationToken active = default;
        Task first = scheduler.ScheduleAsync(false, token =>
        {
            active = token;
            return Task.Delay(Timeout.Infinite, token);
        });
        var seen = new List<int>();
        Task slow = scheduler.ScheduleAsync(true, _ => { seen.Add(1); return Task.CompletedTask; });
        Assert.True(active.IsCancellationRequested);
        Assert.Empty(seen);
        await scheduler.ScheduleAsync(false, _ => { seen.Add(2); return Task.CompletedTask; });
        await Task.WhenAll(first, slow);
        Assert.Equal([2], seen);
        await scheduler.ScheduleAsync(true, _ => { seen.Add(3); return Task.CompletedTask; });
        Assert.Equal([2, 3], seen);
    }
}
