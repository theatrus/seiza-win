using Microsoft.Graphics.Canvas;
using Seiza.App.Models;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Storage.Streams;

namespace Seiza.App.Rendering;

/// <summary>Full-resolution display with automatic GPU tiling for large mosaics.</summary>
internal sealed class CanvasDisplayImage : IDisposable
{
    private RenderedImageData? _image;
    private ICanvasImage? _source;
    private sealed record Band(int Top, int Bottom, int ReadTop, int ReadBottom,
        CanvasVirtualBitmap Bitmap, IRandomAccessStream Stream);
    private readonly List<Band> _bands = [];
    public int Width { get; }
    public int Height { get; }

    private CanvasDisplayImage(RenderedImageData image)
    {
        Width = image.Width; Height = image.Height;
        if (Width <= 0 || Height <= 0 || image.Pixels.Length != (long)Width * Height * 4)
            throw new ArgumentException("The image has an invalid BGRA pixel buffer.", nameof(image));
        _image = image;
    }

    public static async Task<CanvasDisplayImage> CreateAsync(CanvasDevice device, RenderedImageData image,
        bool forceVirtual = false, CancellationToken cancellationToken = default)
    {
        var result = new CanvasDisplayImage(image);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int maximum = device.MaximumBitmapSizeInPixels;
            if (!forceVirtual && image.Pixels.Length <= Array.MaxLength && image.Width <= maximum && image.Height <= maximum)
            {
                // Keep previews inline. A full-frame copy can otherwise occupy the
                // dispatcher for multiple frames. Only the device crosses threads.
                CanvasBitmap Upload() => CanvasBitmap.CreateFromBytes(device, image.Bgra, image.Width, image.Height,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized, 96, CanvasAlphaMode.Ignore);
                result._source = image.Bgra.Length >= 32 * 1024 * 1024
                    ? await Task.Run(Upload, cancellationToken)
                    : Upload();
            }
            else
            {
                // Direct2D caches only requested regions. The seekable BMP view
                // borrows the CPU pixels instead of encoding another huge image.
                // Large single BMP streams can fail in the Windows decoder even with
                // unsigned header sizes. Expose whole rows in independent views.
                int maxRows = (int)((256L * 1024 * 1024 - 54L) / (4L * image.Width));
                if (maxRows == 0) throw new NotSupportedException("A display row exceeds the Windows bitmap limit.");
                // The filter samples beyond the edge of a band, especially at fit
                // zoom. Borrow neighboring rows from the same CPU snapshot while
                // keeping each stream under the decoder limit.
                int padding = image.Height <= maxRows ? 0 : maxRows / 8;
                int rows = maxRows - 2 * padding;
                for (int top = 0; top < image.Height;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int bottom = top + Math.Min(rows, image.Height - top);
                    int readTop = Math.Max(0, top - padding);
                    int readBottom = bottom + Math.Min(padding, image.Height - bottom);
                    var stream = new BgraBitmapStream(image.Pixels, image.Width, readBottom - readTop, readTop).AsRandomAccessStream();
                    try
                    {
                        var bitmap = await CanvasVirtualBitmap.LoadAsync(device, stream,
                            CanvasVirtualBitmapOptions.CacheOnDemand, CanvasAlphaMode.Ignore);
                        result._bands.Add(new(top, bottom, readTop, readBottom, bitmap, stream));
                    }
                    catch { stream.Dispose(); throw; }
                    top = bottom;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    // This immutable CPU snapshot survives disposal of GPU resources on navigation.
    public RenderedImageData Snapshot() => _image ?? throw new ObjectDisposedException(nameof(CanvasDisplayImage));
    public byte[] GetPixelBytes(int x, int y, int width, int height) =>
        ImageTileLayout.CopyPixels(Snapshot().Pixels, Width, Height, new(x, y, width, height));

    public void Draw(CanvasDrawingSession drawing, Rect destination, CanvasImageInterpolation interpolation)
    {
        ObjectDisposedException.ThrowIf(_image is null, this);
        if (_source is not null)
        {
            drawing.DrawImage(_source, destination, new Rect(0, 0, Width, Height), 1, interpolation);
            return;
        }
        double MapRow(int row) => destination.Y + destination.Height * row / Height;
        double pixelsPerDip = drawing.Dpi / 96.0;
        double ClipEdge(int row) => Math.Round(MapRow(row) * pixelsPerDip) / pixelsPerDip;
        foreach (var band in _bands)
        {
            // Snap only the clip, never the image transform. Adjacent bands
            // paint disjoint device pixels with the same source-to-screen scale.
            double top = band.Top == 0 ? destination.Top - 1 : ClipEdge(band.Top);
            double bottom = band.Bottom == Height ? destination.Bottom + 1 : ClipEdge(band.Bottom);
            if (bottom <= top) continue;
            using var clip = _bands.Count == 1 ? null : drawing.CreateLayer(1,
                new Rect(destination.Left - 1, top, destination.Width + 2, bottom - top));
            drawing.DrawImage(band.Bitmap, new Rect(destination.X, MapRow(band.ReadTop), destination.Width,
                MapRow(band.ReadBottom) - MapRow(band.ReadTop)), new Rect(0, 0, Width, band.ReadBottom - band.ReadTop),
                1, interpolation);
        }
    }
    public void Dispose()
    {
        (_source as IDisposable)?.Dispose(); _source = null;
        foreach (var band in _bands)
        {
            band.Bitmap.Dispose();
            band.Stream.Dispose();
        }
        _bands.Clear();
        _image = null;
    }
}
