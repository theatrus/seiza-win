using Seiza.App.Interop;
using Seiza.App.Models;

namespace Seiza.App.Services;

internal sealed class ImageStackSnapshot : IDisposable, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SafeStackSnapshotHandle? _handle;
    private bool _disposed;
    private readonly string[] _protectedPaths;

    internal ImageStackSnapshot(SafeStackSnapshotHandle handle, string[] protectedPaths)
    {
        _handle = handle;
        _protectedPaths = (string[])protectedPaths.Clone();
        nint nativeHandle = handle.DangerousGetHandle();
        AcceptedFrames = checked((int)NativeMethods.GetStackSnapshotAcceptedFrames(nativeHandle));
        RejectedFrames = checked((int)NativeMethods.GetStackSnapshotRejectedFrames(nativeHandle));
    }

    public int AcceptedFrames { get; }

    public int RejectedFrames { get; }

    internal async Task<MosaicCoverage?> AnalyzeCoverageAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = RequireHandle().DangerousGetHandle();
            return await Task.Run(() => ReadCoverage(snapshot, token), token).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static unsafe MosaicCoverage? ReadCoverage(nint snapshot, CancellationToken token)
    {
        int width = checked((int)NativeMethods.GetStackSnapshotWidth(snapshot));
        int height = checked((int)NativeMethods.GetStackSnapshotHeight(snapshot));
        int channels = checked((int)NativeMethods.GetStackSnapshotChannels(snapshot));
        int length = checked(width * height * channels);
        nint counts = NativeMethods.GetStackSnapshotCoverage(snapshot);
        nint image = NativeMethods.GetStackSnapshotImage(snapshot);
        if (length == 0 || NativeMethods.GetStackSnapshotDataLength(snapshot) != (nuint)length ||
            counts == 0 || image == 0) return null;

        // Both borrowed planes stay under the snapshot gate. Only the thumbnail survives.
        return MosaicCoverage.Analyze(width, height, channels,
            new ReadOnlySpan<uint>((void*)counts, length),
            new ReadOnlySpan<float>((void*)image, length), token);
    }

    public Task WriteFitsAsync(
        string outputPath,
        CancellationToken cancellationToken = default) =>
        WriteFitsAsync(outputPath, null, null, cancellationToken);

    public Task WriteFitsAsync(
        string outputPath,
        IReadOnlyList<string>? additionalProtectedPaths,
        CancellationToken cancellationToken = default) =>
        WriteFitsAsync(outputPath, additionalProtectedPaths, null, cancellationToken);

    public async Task WriteFitsAsync(
        string outputPath,
        IReadOnlyList<string>? additionalProtectedPaths,
        Action? validateDestination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        outputPath = Path.GetFullPath(outputPath);
        string[] protectedPaths = additionalProtectedPaths is null
            ? _protectedPaths
            : [.. _protectedPaths, .. additionalProtectedPaths];
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SafeStackSnapshotHandle handle = RequireHandle();
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(() =>
            {
                // The native writer sees a staging filename. Guard the final
                // destination too, before atomic publication can replace it.
                void ValidateDestination()
                {
                    StackOutputProtection.ValidateDestination(outputPath, protectedPaths);
                    validateDestination?.Invoke();
                }
                ValidateDestination();
                AtomicOutputFile.Write(
                    outputPath,
                    stagingPath =>
                    {
                        nint error = 0;
                        if (!NativeMethods.WriteStackSnapshotFits(
                                handle.DangerousGetHandle(),
                                stagingPath,
                                out error))
                        {
                            throw NativeString.TakeError(
                                error,
                                "The Seiza core could not write the stacked image.");
                        }
                    },
                    ValidateDestination,
                    cancellationToken);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            DisposeHandle();
        }
        finally
        {
            _gate.Release();
        }
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            DisposeHandle();
        }
        finally
        {
            _gate.Release();
        }
        GC.SuppressFinalize(this);
    }

    private SafeStackSnapshotHandle RequireHandle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _handle
            ?? throw new ObjectDisposedException(nameof(ImageStackSnapshot));
    }

    private void DisposeHandle()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _handle?.Dispose();
        _handle = null;
    }
}
