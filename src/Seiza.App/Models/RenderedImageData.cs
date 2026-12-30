namespace Seiza.App.Models;

public sealed record RenderedImageData
{
    public RenderedImageData(byte[] bgra, int width, int height, ImageMetadata metadata)
        : this(new DisplayPixels(bgra), width, height, metadata) { }

    internal RenderedImageData(DisplayPixels pixels, int width, int height, ImageMetadata metadata)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Metadata = metadata;
    }

    internal DisplayPixels Pixels { get; init; }
    public byte[] Bgra
    {
        get => Pixels.Contiguous;
        init => Pixels = new(value);
    }
    public int Width { get; }
    public int Height { get; }
    public ImageMetadata Metadata { get; init; }
    /// <summary>What the AI steps reported, such as a missing catalog.</summary>
    internal IReadOnlyList<string> AiNotes { get; init; } = [];
}

// WIC reads a seekable stream. Keep its offsets 64-bit even when the underlying
// managed arrays must be smaller than 2 GiB.
internal sealed class DisplayPixels
{
    private readonly byte[][] _blocks;
    private readonly int _blockSize;
    internal long Length { get; }
    internal byte[] Contiguous => _blocks.Length == 1 ? _blocks[0]
        : throw new NotSupportedException("This image is too large for single-buffer export or clipboard copy.");

    internal DisplayPixels(byte[] pixels)
    {
        _blocks = [pixels];
        _blockSize = pixels.Length;
        Length = pixels.Length;
    }

    internal DisplayPixels(long length, int blockSize, Func<long, int, byte[]> load)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize);
        Length = length;
        _blockSize = blockSize;
        _blocks = new byte[checked((int)((length - 1) / blockSize + 1))][];
        for (int i = 0; i < _blocks.Length; i++)
        {
            long offset = (long)i * blockSize;
            int size = (int)Math.Min(blockSize, length - offset);
            _blocks[i] = load(offset, size);
            if (_blocks[i].Length != size) throw new InvalidDataException("Invalid display block size.");
        }
    }

    internal void CopyTo(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset > Length - destination.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        while (!destination.IsEmpty)
        {
            byte[] block = _blocks[offset / _blockSize];
            int start = (int)(offset % _blockSize);
            int count = Math.Min(block.Length - start, destination.Length);
            block.AsSpan(start, count).CopyTo(destination);
            offset += count;
            destination = destination[count..];
        }
    }
}
