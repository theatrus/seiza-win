using System.Buffers.Binary;
using Seiza.App.Rendering;
using Xunit;
using Seiza.App.Models;

namespace Seiza.App.Tests;

public sealed class BgraBitmapStreamTests
{
    [Fact]
    public void MosaicStreamReadsBeyondSignedOffsetsAndAcrossBlocks()
    {
        const int size = 1024 * 1024;
        byte[] shared = new byte[size];
        shared[^1] = 37;
        shared[0] = 42;
        const long length = 21790L * 29265 * 4;
        DisplayPixels pixels = new(length, size, (_, count) => count == size ? shared : new byte[count]);
        using var stream = new BgraBitmapStream(pixels, 21790, 29265);
        byte[] header = new byte[54];
        stream.ReadExactly(header);
        Assert.Equal((uint)length + 54, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(2)));
        Assert.Equal((uint)length, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(34)));
        stream.Position = 54L + int.MaxValue;
        Assert.Equal(37, stream.ReadByte());
        Assert.Equal(42, stream.ReadByte());
        Assert.Equal(4, ImageTileLayout.CopyPixels(pixels, 21790, 29265, new(21789, 29264, 1, 1)).Length);
    }

    [Fact]
    public void RandomReadsCrossTheHeaderAndPixelBoundaryWithoutCopyingOrFlippingRows()
    {
        byte[] pixels = [11, 22, 33, 255, 44, 55, 66, 255];
        using var stream = new BgraBitmapStream(pixels, 1, 2);
        byte[] file = new byte[stream.Length];
        stream.ReadExactly(file);
        Assert.Equal("BM", System.Text.Encoding.ASCII.GetString(file, 0, 2));
        Assert.Equal(-2, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(22)));
        Assert.Equal(pixels, file.AsSpan(54).ToArray());
        stream.Seek(50, SeekOrigin.Begin);
        byte[] crossing = new byte[8]; stream.ReadExactly(crossing);
        Assert.Equal(file.AsSpan(50, 8).ToArray(), crossing);
        stream.Seek(-4, SeekOrigin.End);
        byte[] last = new byte[4]; stream.ReadExactly(last);
        Assert.Equal(pixels.AsSpan(4).ToArray(), last);
        Assert.Equal(0, stream.Read(last));
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
        stream.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stream.Read(last));
        Assert.Equal(new byte[] { 11, 22, 33, 255, 44, 55, 66, 255 }, pixels);
    }
}
