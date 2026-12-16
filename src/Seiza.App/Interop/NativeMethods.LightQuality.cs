using System.Runtime.InteropServices;

namespace Seiza.App.Interop;

internal static partial class NativeMethods
{
    [LibraryImport(LibraryName, EntryPoint = "seiza_measure_light_quality_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint MeasureLightQuality(string requestJson, out nint error);

    [LibraryImport(LibraryName, EntryPoint = "seiza_classify_light_quality_json", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint ClassifyLightQuality(string requestJson, out nint error);
}
