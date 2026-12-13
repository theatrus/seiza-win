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
    private readonly List<(int Top, int Height, CanvasVirtualBitmap Bitmap, IRandomAccessStream Stream)> _bands = [];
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
                int rows = (int)((256L * 1024 * 1024 - 54L) / (4L * image.Width));
                if (rows == 0) throw new NotSupportedException("A display row exceeds the Windows bitmap limit.");
                for (int top = 0; top < image.Height;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int height = Math.Min(rows, image.Height - top);
                    var stream = new BgraBitmapStream(image.Pixels, image.Width, height, top).AsRandomAccessStream();
                    try
                    {
                        var bitmap = await CanvasVirtualBitmap.LoadAsync(device, stream,
                            CanvasVirtualBitmapOptions.CacheOnDemand, CanvasAlphaMode.Ignore);
                        result._bands.Add((top, height, bitmap, stream));
                    }
                    catch { stream.Dispose(); throw; }
                    top += height;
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
            drawing.DrawImage(_source, destination, new Rect(0, 0, Width, Height), 1, interpolation);
        foreach (var band in _bands)
        {
            double top = destination.Y + destination.Height * band.Top / Height;
            double bottom = destination.Y + destination.Height * (band.Top + band.Height) / Height;
            drawing.DrawImage(band.Bitmap, new Rect(destination.X, top, destination.Width, bottom - top),
                new Rect(0, 0, Width, band.Height), 1, interpolation);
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
