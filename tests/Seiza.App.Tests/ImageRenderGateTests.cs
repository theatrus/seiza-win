using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class ImageRenderGateTests
{
    [Fact]
    public async Task ForegroundPassesWaitingThumbnailsWithoutOverlappingActiveRender()
    {
        var gate = new ImageRenderGate();
        await gate.WaitAsync(default, thumbnail: true);
        Task first = gate.WaitAsync(default, thumbnail: true);
        Task second = gate.WaitAsync(default, thumbnail: true);
        Task viewer = gate.WaitAsync(default);
        Task export = gate.WaitAsync(default);
        Assert.False(viewer.IsCompleted);
        Assert.False(first.IsCompleted);

        gate.Release();
        await viewer.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(export.IsCompleted);
        Assert.False(first.IsCompleted);
        gate.Release();
        await export.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(first.IsCompleted);
        gate.Release();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(second.IsCompleted);
        gate.Release();
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        gate.Release();
    }

    [Fact]
    public async Task CancelledWaitsDoNotConsumeOrDuplicateTheSlot()
    {
        var gate = new ImageRenderGate();
        using var cancellation = new CancellationTokenSource();
        await gate.WaitAsync(default);
        Task abandoned = gate.WaitAsync(cancellation.Token);
        Task thumbnail = gate.WaitAsync(default, thumbnail: true);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.WaitAsync(cancellation.Token));
        Assert.False(thumbnail.IsCompleted);
        gate.Release();
        await thumbnail.WaitAsync(TimeSpan.FromSeconds(5));
        gate.Release();
        await gate.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        gate.Release();
    }
}
