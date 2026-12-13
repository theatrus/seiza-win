using System.Runtime.InteropServices;
using Seiza.App.Models;

namespace Seiza.App.Services;

/// <summary>One previous CPU snapshot per document, sharing a process-wide byte limit.</summary>
internal sealed partial class PreviousImageCache
{
    internal sealed record Entry(ImageSourceHeader Header, FitsImageProcessingConfiguration Recipe, RenderedImageData Image);
    private static readonly History Shared = new();
    private static readonly Timer PressureCheck = new(_ => Shared.Trim(HistoryBudget()));
    private readonly History _history;
    private readonly LinkedListNode<Entry?> _previous = new(null);
    private Entry? _current;

    internal PreviousImageCache(History? history = null) => _history = history ?? Shared;

    internal RenderedImageData? Take(ImageSourceHeader? header, FitsImageProcessingConfiguration recipe)
    {
        Entry? previous = _history.Take(_previous);
        // ReadHeader reuses the same instance only while the path's file stamp
        // matches. A fresh read (including cache eviction) must miss even for
        // identical header values, since the underlying pixels can differ.
        return previous is not null && ReferenceEquals(previous.Header, header) && previous.Recipe.Equals(recipe)
            ? previous.Image : null;
    }

    internal void Commit(ImageSourceHeader? header, FitsImageProcessingConfiguration recipe,
        RenderedImageData image, long? historyBudget)
    {
        // The committed bitmap already owns the current pixels.
        Entry? next = header is not null && recipe.Ai is null && !recipe.InteractivePreview
            ? new(header, recipe.Clone(), image) : null;
        _history.Replace(_previous, next is null ? null : _current, historyBudget);
        _current = next;
    }

    internal void Clear()
    {
        _history.Take(_previous);
        _current = null;
    }

    // A node holds only its snapshot, never the window or its current frame.
    internal sealed class History
    {
        private readonly Lock _lock = new();
        private readonly LinkedList<Entry?> _frames = new();
        private long _bytes;

        internal Entry? Take(LinkedListNode<Entry?> slot)
        {
            lock (_lock) return Remove(slot);
        }

        private Entry? Remove(LinkedListNode<Entry?> slot)
        {
            Entry? old = slot.Value;
            if (old is null) return null;
            _frames.Remove(slot);
            _bytes -= old.Image.Bgra.LongLength;
            slot.Value = null;
            return old;
        }

        internal void Replace(LinkedListNode<Entry?> slot, Entry? entry, long? budget)
        {
            lock (_lock)
            {
                Remove(slot);
                // A non-navigation commit clears only this document.
                if (budget is not long limit) return;
                if (entry is not null && entry.Image.Bgra.LongLength <= limit)
                {
                    slot.Value = entry;
                    _frames.AddLast(slot);
                    _bytes += entry.Image.Bgra.LongLength;
                }
                TrimLocked(limit);
            }
        }

        internal void Trim(long budget)
        {
            lock (_lock) TrimLocked(budget);
        }

        private void TrimLocked(long budget)
        {
            while (_bytes > budget && _frames.First is { } oldest) Remove(oldest);
            if (ReferenceEquals(this, Shared) && _frames.Count != 0)
                PressureCheck.Change(3000, Timeout.Infinite);
        }
    }

    internal static long HistoryBudget()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!OperatingSystem.IsWindows() || GlobalMemoryStatusEx(ref status) == 0) return 0;
        return Budget(Math.Min((long)status.Total, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes),
            (long)status.Available, status.Load);
    }

    internal static long Budget(long total, long available, uint load) =>
        load >= 85 || available < 1024L * 1024 * 1024 ? 0 :
        Math.Min(256L * 1024 * 1024, Math.Min(total / 64, available / 16));

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong Total;
        public ulong Available;
        // The remaining MEMORYSTATUSEX fields describe paging and virtual memory.
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalMemoryStatusEx(ref MemoryStatus status);
}
