using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Seiza.App.Interop;
using Seiza.App.Models;

namespace Seiza.App.Services;

internal static unsafe class SeizaCore
{
    public static string Version
    {
        get
        {
            nint value = NativeMethods.GetCoreVersion();
            return Marshal.PtrToStringUTF8(value) ?? "unknown";
        }
    }

    public static RenderedImageData Render(
        string path,
        uint maxDimension = 0,
        FitsImageProcessingConfiguration? processing = null)
    {
        processing = ColorWorkflowService.ProcessingFor(path, processing ?? ColorWorkflowService.InitialProcessingFor(path));
        nint error = 0;
        nint rawHandle = IsAstronomyImage(path)
            ? NativeMethods.OpenRenderedImageWithStretchConfiguration(
                path,
                (processing ?? FitsImageProcessingConfiguration.Default).ToJson(),
                maxDimension,
                out error)
            : NativeMethods.OpenRenderedImage(
                path,
                0.2,
                -2.8,
                maxDimension,
                0,
                out error);

        if (rawHandle == 0)
        {
            throw ReadError(error);
        }

        using SafeRenderedImageHandle image = new(rawHandle);
        return CopyRenderedImage(image);
    }

    internal static RenderedImageData CopyRenderedImage(SafeRenderedImageHandle image)
    {
        nint handle = image.DangerousGetHandle();
        int width = checked((int)NativeMethods.GetRenderedImageWidth(handle));
        int height = checked((int)NativeMethods.GetRenderedImageHeight(handle));
        long expectedLength = checked((long)width * height * 4);
        long byteLength = checked((long)NativeMethods.GetRenderedImageBgraLength(handle));
        nint pixelPointer = NativeMethods.GetRenderedImageBgra(handle);
        nint metadataPointer = NativeMethods.GetRenderedImageMetadataJson(handle);

        if (width <= 0 || height <= 0 || byteLength != expectedLength ||
            pixelPointer == 0 || metadataPointer == 0)
        {
            throw new SeizaCoreException("The Seiza native core returned an invalid image.");
        }

        int blockSize = byteLength <= Array.MaxLength ? (int)byteLength : 64 * 1024 * 1024;
        DisplayPixels bgra = new(byteLength, blockSize, (offset, size) =>
        {
            byte[] block = GC.AllocateUninitializedArray<byte>(size);
            Marshal.Copy(pixelPointer + checked((nint)offset), block, 0, size);
            return block;
        });

        string metadataJson = Marshal.PtrToStringUTF8(metadataPointer)
            ?? throw new SeizaCoreException("The Seiza native core returned invalid metadata.");
        ImageMetadata metadata = JsonSerializer.Deserialize(
            metadataJson,
            SeizaJsonSerializerContext.Default.ImageMetadata)
            ?? throw new SeizaCoreException("The Seiza native core returned invalid metadata.");

        return new RenderedImageData(bgra, width, height, metadata);
    }

    public static RenderedImage16Data Render16(
        string path,
        FitsImageProcessingConfiguration? processing = null)
    {
        processing = ColorWorkflowService.ProcessingFor(path, processing ?? ColorWorkflowService.InitialProcessingFor(path));
        nint error = 0;
        nint rawHandle = NativeMethods.OpenRenderedImage16WithStretchConfiguration(
            path,
            (processing ?? FitsImageProcessingConfiguration.Default).ToJson(),
            0,
            out error);
        if (rawHandle == 0)
        {
            throw ReadError(error);
        }

        using SafeRenderedImage16Handle image = new(rawHandle);
        nint handle = image.DangerousGetHandle();
        int width = checked((int)NativeMethods.GetRenderedImage16Width(handle));
        int height = checked((int)NativeMethods.GetRenderedImage16Height(handle));
        int expectedLength = checked(width * height * 4);
        int elementLength = checked((int)NativeMethods.GetRenderedImage16RgbaLength(handle));
        nint pixelPointer = NativeMethods.GetRenderedImage16Rgba(handle);
        nint metadataPointer = NativeMethods.GetRenderedImage16MetadataJson(handle);

        if (width <= 0 || height <= 0 || elementLength != expectedLength ||
            pixelPointer == 0 || metadataPointer == 0)
        {
            throw new SeizaCoreException("The Seiza native core returned an invalid 16-bit image.");
        }

        int byteLength = checked(elementLength * sizeof(ushort));
        byte[] rgbaBytes = GC.AllocateUninitializedArray<byte>(byteLength);
        Marshal.Copy(pixelPointer, rgbaBytes, 0, byteLength);

        string metadataJson = Marshal.PtrToStringUTF8(metadataPointer)
            ?? throw new SeizaCoreException("The Seiza native core returned invalid metadata.");
        ImageMetadata metadata = JsonSerializer.Deserialize(
            metadataJson,
            SeizaJsonSerializerContext.Default.ImageMetadata)
            ?? throw new SeizaCoreException("The Seiza native core returned invalid metadata.");

        return new RenderedImage16Data(rgbaBytes, width, height, metadata);
    }

    private static bool IsAstronomyImage(string path) =>
        ImageFileTypes.IsAstronomyImage(path);

    public static CatalogStatus GetCatalogStatus(string? catalogDirectory)
    {
        nint error = 0;
        nint json = NativeMethods.GetCatalogStatusJson(catalogDirectory, out error);
        if (json == 0)
        {
            throw ReadError(error, "The Seiza native core could not inspect the catalog.");
        }

        try
        {
            string value = Marshal.PtrToStringUTF8(json)
                ?? throw new SeizaCoreException("The Seiza native core returned invalid catalog status.");
            return JsonSerializer.Deserialize(
                value,
                SeizaJsonSerializerContext.Default.CatalogStatus)
                ?? throw new SeizaCoreException("The Seiza native core returned invalid catalog status.");
        }
        finally
        {
            NativeMethods.FreeString(json);
        }
    }

    public static SolveResult Solve(
        string path,
        string? catalogDirectory,
        double minimumScaleArcsecPerPixel = 0.1,
        double maximumScaleArcsecPerPixel = 20.0,
        byte sipOrder = 0,
        double timeLimitSeconds = 120,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool bounded = System.Version.TryParse(Version, out var version) && version >= new System.Version(0, 32, 0);
        using var signal = bounded ? new SafeCancelSignalHandle(NativeMethods.CreateCancelSignal()) : null;
        if (signal?.IsInvalid == true) throw new SeizaCoreException("Could not create the solve cancellation signal.");
        using var registration = signal is null ? default : cancellationToken.UnsafeRegister(static state => ((SafeCancelSignalHandle)state!).Cancel(), signal);
        nint error = 0;
        nint json = bounded ? NativeMethods.SolveImageWithLimitsJson(path, catalogDirectory,
            minimumScaleArcsecPerPixel, maximumScaleArcsecPerPixel, sipOrder, timeLimitSeconds, signal!, out error) : NativeMethods.SolveImageJson(
            path,
            catalogDirectory,
            minimumScaleArcsecPerPixel,
            maximumScaleArcsecPerPixel,
            sipOrder,
            out error);
        if (json == 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                if (error != 0) NativeMethods.FreeString(error);
                cancellationToken.ThrowIfCancellationRequested();
            }
            throw ReadError(error, "The Seiza native core could not solve the image.");
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string value = Marshal.PtrToStringUTF8(json)
                ?? throw new SeizaCoreException("The Seiza native core returned an invalid solve result.");
            return JsonSerializer.Deserialize(
                value,
                SeizaJsonSerializerContext.Default.SolveResult)
                ?? throw new SeizaCoreException("The Seiza native core returned an invalid solve result.");
        }
        finally
        {
            NativeMethods.FreeString(json);
        }
    }

    public static void SetupCatalog(
        string? catalogDirectory,
        CatalogSetupPreset preset,
        Action<CatalogSetupProgress> progress)
    {
        GCHandle callbackState = GCHandle.Alloc(progress);
        nint error = 0;
        try
        {
            bool succeeded = NativeMethods.SetupCatalog(
                catalogDirectory,
                (uint)preset,
                &CatalogProgressCallback,
                GCHandle.ToIntPtr(callbackState),
                out error);
            if (!succeeded)
            {
                throw ReadError(error, "The Seiza native core could not set up the catalog.");
            }
        }
        finally
        {
            callbackState.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CatalogProgressCallback(nint json, nint context)
    {
        try
        {
            if (json == 0 || context == 0)
            {
                return;
            }

            string? value = Marshal.PtrToStringUTF8(json);
            CatalogSetupProgress? update = value is null
                ? null
                : JsonSerializer.Deserialize(
                    value,
                    SeizaJsonSerializerContext.Default.CatalogSetupProgress);
            if (update is null)
            {
                return;
            }

            GCHandle callbackState = GCHandle.FromIntPtr(context);
            if (callbackState.Target is Action<CatalogSetupProgress> progress)
            {
                progress(update);
            }
        }
        catch
        {
            // Managed exceptions must never cross the native callback boundary.
        }
    }

    private static SeizaCoreException ReadError(nint error, string fallbackMessage = "The Seiza native core could not render the image.")
    {
        if (error == 0)
        {
            return new SeizaCoreException(fallbackMessage);
        }

        try
        {
            string message = Marshal.PtrToStringUTF8(error)
                ?? "The Seiza native core returned an unknown error.";
            return new SeizaCoreException(message);
        }
        finally
        {
            NativeMethods.FreeString(error);
        }
    }
}
