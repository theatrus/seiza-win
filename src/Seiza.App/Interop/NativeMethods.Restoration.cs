using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Seiza.App.Interop;

internal static partial class NativeMethods
{
    [LibraryImport(LibraryName, EntryPoint = "seiza_onnxruntime_installed_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint InstalledOnnxRuntime(string directory, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_onnxruntime_install_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial nint InstallOnnxRuntime(string directory,
        delegate* unmanaged[Cdecl]<nint, nint, void> progress, SafeCancelSignalHandle cancel,
        nint context, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_list_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint ListModels(string store, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_catalog_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetModelCatalog(string? options, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_download_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial nint DownloadModel(string? name, string store, string? options,
        delegate* unmanaged[Cdecl]<nint, nint, void> progress, nint context, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_install_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint InstallModel(string bundle, string store, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_verify", StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool VerifyModel(string bundle, string store, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_remove", StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool RemoveModel(string name, string store, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_backends_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetRestorationBackends(string options, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_noise_model_open", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OpenNoiseModel(string model, string options, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_noise_model_free")]
    internal static partial void FreeNoiseModel(nint model);

    [LibraryImport(LibraryName, EntryPoint = "seiza_noise_model_denoise_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial nint RunRestoration(SafeNoiseModelHandle model, string input,
        [MarshalAs(UnmanagedType.U1)] bool center, delegate* unmanaged[Cdecl]<nuint, nuint, nuint, nuint, nint, void> progress,
        SafeCancelSignalHandle cancel, nint context, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_noise_model_denoise_file_region", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial nint RunRestorationRegion(SafeNoiseModelHandle model, string input,
        nuint x, nuint y, nuint width, nuint height,
        delegate* unmanaged[Cdecl]<nuint, nuint, nuint, nuint, nint, void> progress,
        SafeCancelSignalHandle cancel, nint context, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_file_restoration_write_preview_in_context", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint BlendRestorationPreviewInContext(SafeRestorationHandle result, string source, string output,
        float high, float low, float scalePx, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_file_restoration_write_preview_linear", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint BlendRestorationPreviewLinear(SafeRestorationHandle result, string output,
        float high, float low, float scalePx, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_file_restoration_write", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint BlendRestoration(SafeRestorationHandle result, string output, string? original,
        float high, float low, float scalePx, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_file_restoration_free")]
    internal static partial void FreeRestoration(nint result);

    [LibraryImport(LibraryName, EntryPoint = "seiza_model_output_version")]
    internal static partial nint ModelOutputVersion();

    [LibraryImport(LibraryName, EntryPoint = "seiza_starless_model_backend")]
    internal static partial nint StarlessBackend(SafeFileModelHandle model, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_sharpen_model_backend")]
    internal static partial nint SharpenBackend(SafeFileModelHandle model, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_starless_model_tile")]
    internal static partial nuint StarlessTile(SafeFileModelHandle model);

    [LibraryImport(LibraryName, EntryPoint = "seiza_sharpen_model_tile")]
    internal static partial nuint SharpenTile(SafeFileModelHandle model);

    [LibraryImport(LibraryName, EntryPoint = "seiza_starless_model_open", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OpenStarlessModel(string model, string options, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_starless_model_free")]
    internal static partial void FreeStarlessModel(nint model);

    [LibraryImport(LibraryName, EntryPoint = "seiza_starless_model_remove_stars_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial nint RunStarlessFile(SafeFileModelHandle model, string input, string request,
        delegate* unmanaged[Cdecl]<nuint, nuint, nuint, nuint, nint, void> progress,
        SafeCancelSignalHandle cancel, nint context, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_sharpen_model_open", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OpenSharpenModel(string model, string options, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_sharpen_model_free")]
    internal static partial void FreeSharpenModel(nint model);

    [LibraryImport(LibraryName, EntryPoint = "seiza_sharpen_model_sharpen_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial nint RunSharpenFile(SafeFileModelHandle model, string input, string output, string request,
        delegate* unmanaged[Cdecl]<nuint, nuint, nuint, nuint, nint, void> progress,
        SafeCancelSignalHandle cancel, nint context, out nint error);
}

internal sealed class SafeFileModelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly bool _isStarless;

    internal SafeFileModelHandle(nint value, bool isStarless) : base(ownsHandle: true)
    {
        _isStarless = isStarless;
        SetHandle(value);
    }

    protected override bool ReleaseHandle()
    {
        if (_isStarless) NativeMethods.FreeStarlessModel(handle);
        else NativeMethods.FreeSharpenModel(handle);
        return true;
    }
}

internal sealed class SafeNoiseModelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal SafeNoiseModelHandle(nint value) : base(ownsHandle: true) => SetHandle(value);

    protected override bool ReleaseHandle()
    {
        NativeMethods.FreeNoiseModel(handle);
        return true;
    }
}

internal sealed class SafeRestorationHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal SafeRestorationHandle(nint value) : base(ownsHandle: true) => SetHandle(value);

    protected override bool ReleaseHandle()
    {
        NativeMethods.FreeRestoration(handle);
        return true;
    }
}
