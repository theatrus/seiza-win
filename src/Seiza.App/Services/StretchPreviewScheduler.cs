namespace Seiza.App.Services;

/// <summary>Owned by one editor. Calls and continuations run on its UI thread.</summary>
internal sealed class StretchPreviewScheduler
{
    private CancellationTokenSource? _current;
    private Func<CancellationToken, Task>? _pending;
    private bool _interactive;

    internal async Task ScheduleAsync(bool expensive, Func<CancellationToken, Task> render)
    {
        // Let a stretch finish during a continuous drag. Cancelling every frame
        // when input outruns the renderer would starve the display.
        if (!expensive && _interactive)
        {
            _pending = render;
            return;
        }

        Cancel();
        using var session = new CancellationTokenSource();
        _current = session;
        _interactive = !expensive;
        try
        {
            if (expensive) await Task.Delay(140, session.Token);
            while (!session.IsCancellationRequested)
            {
                await render(session.Token);
                if (session.IsCancellationRequested || _pending is null) break;
                render = _pending;
                _pending = null;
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
        current?.Cancel();
    }
}
