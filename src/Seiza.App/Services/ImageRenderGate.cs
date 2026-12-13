namespace Seiza.App.Services;

/// <summary>One native render at a time. Queued thumbnails yield to viewer and export requests.</summary>
internal sealed class ImageRenderGate
{
    private readonly Lock _lock = new();
    private readonly Queue<TaskCompletionSource> _foreground = new();
    private readonly Queue<TaskCompletionSource> _thumbnails = new();
    private bool _busy;

    internal async Task WaitAsync(CancellationToken token, bool thumbnail = false)
    {
        token.ThrowIfCancellationRequested();
        TaskCompletionSource waiter;
        lock (_lock)
        {
            if (!_busy)
            {
                _busy = true;
                return;
            }
            waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            (thumbnail ? _thumbnails : _foreground).Enqueue(waiter);
        }

        // Cancellation and handoff compete for the same completion. If handoff
        // wins, the caller owns the gate and releases it even on cancellation.
        using var registration = token.Register(() => waiter.TrySetCanceled(token));
        await waiter.Task.ConfigureAwait(false);
    }

    internal void Release()
    {
        lock (_lock)
        {
            while (_foreground.TryDequeue(out var waiter) || _thumbnails.TryDequeue(out waiter))
                if (waiter.TrySetResult()) return;
            _busy = false;
        }
    }
}
