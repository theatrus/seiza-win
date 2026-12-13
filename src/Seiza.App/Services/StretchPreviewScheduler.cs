using System.Diagnostics;

namespace Seiza.App.Services;

/// <summary>Owned by one editor. Calls and continuations run on its UI thread.</summary>
internal sealed class StretchPreviewScheduler
{
    private CancellationTokenSource? _current;
    private Func<CancellationToken, Task>? _pending;
    private bool _interactive;
    private long _readyAt;
    private TaskCompletionSource? _wake;
    private bool _flushPending;

    // Keep the core's prepared 2048px preview warm. Changing dimensions here
    // would require decoding the source again while the user is dragging.
    internal static int RestMilliseconds(double renderMs, int processors) =>
        processors <= 4 ? (int)Math.Clamp(renderMs * 1.5, 45, 75) :
        renderMs >= 30 ? (int)Math.Min(renderMs, 60) : 0;

    internal void FinishDrag()
    {
        _readyAt = 0;
        _flushPending = _pending is not null;
        _wake?.TrySetResult();
    }

    internal async Task ScheduleAsync(bool expensive, Func<CancellationToken, Task> render)
    {
        // Let a stretch finish during a continuous drag. Cancelling every frame
        // when input outruns the renderer would starve the display.
        if (!expensive && _interactive)
        {
            _pending = render;
            return;
        }

        long readyAt = expensive ? 0 : _readyAt;
        Cancel();
        using var session = new CancellationTokenSource();
        _current = session;
        _interactive = !expensive;
        try
        {
            if (expensive) await Task.Delay(140, session.Token);
            while (!session.IsCancellationRequested)
            {
                TimeSpan rest = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), readyAt);
                if (rest > TimeSpan.Zero)
                {
                    _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    await Task.WhenAny(_wake.Task, Task.Delay(rest, session.Token));
                    session.Token.ThrowIfCancellationRequested();
                    _wake = null;
                }
                render = _pending ?? render;
                _pending = null;
                _flushPending = false;
                long start = Stopwatch.GetTimestamp();
                await render(session.Token);
                if (session.IsCancellationRequested || expensive) break;
                int pause = RestMilliseconds(Stopwatch.GetElapsedTime(start).TotalMilliseconds, Environment.ProcessorCount);
                readyAt = _readyAt = _flushPending ? 0 : Stopwatch.GetTimestamp() + pause * Stopwatch.Frequency / 1000;
                if (_pending is null) break;
            }
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            // The draft changed mode, became invalid or the editor closed.
        }
        finally
        {
            if (_current == session)
            {
                _current = null;
                _interactive = false;
            }
        }
    }

    internal void Cancel()
    {
        var current = _current;
        _current = null;
        _interactive = false;
        _pending = null;
        _wake = null;
        _readyAt = 0;
        _flushPending = false;
        current?.Cancel();
    }
}
