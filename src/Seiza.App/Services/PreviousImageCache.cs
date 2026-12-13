using Seiza.App.Models;

namespace Seiza.App.Services;

/// <summary>One previous CPU snapshot for back-and-forth navigation in a document.</summary>
internal sealed class PreviousImageCache
{
    // Current pixels are already owned by the committed bitmap. Never retain GPU objects.
    private sealed record Entry(ImageSourceHeader Header, FitsImageProcessingConfiguration Recipe, RenderedImageData Image);
    private Entry? _current;
    private Entry? _previous;

    internal RenderedImageData? Take(ImageSourceHeader? header, FitsImageProcessingConfiguration recipe)
    {
        Entry? previous = _previous;
        _previous = null; // Drop the old buffer before rendering a third frame.
        // ReadHeader reuses the same instance only while the path's file stamp
        // matches. A fresh read (including cache eviction) must miss even for
        // identical header values, since the underlying pixels can differ.
        return previous is not null && ReferenceEquals(previous.Header, header) && previous.Recipe.Equals(recipe)
            ? previous.Image : null;
    }

    internal void Commit(ImageSourceHeader? header, FitsImageProcessingConfiguration recipe,
        RenderedImageData image, long historyBudget)
    {
        Entry? next = header is not null && recipe.Ai is null && !recipe.InteractivePreview
            ? new(header, recipe.Clone(), image) : null;
        _previous = next is not null && _current?.Image.Bgra.LongLength <= historyBudget ? _current : null;
        _current = next;
    }

    internal static long HistoryBudget()
    {
        var memory = GC.GetGCMemoryInfo();
        return memory.MemoryLoadBytes < memory.HighMemoryLoadThresholdBytes
            ? Math.Min(256L * 1024 * 1024, memory.TotalAvailableMemoryBytes / 32) : 0;
    }

    internal void Clear() => _previous = _current = null;
}
