using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Seiza.App.Interop;

namespace Seiza.App.Services;

internal sealed record LightQualityOptions(string? Filter, string? Panel);
internal sealed record LightQualityRequest(string Path, LightQualityOptions Options);
internal sealed record LightAssessment(string Status, string Reason, string[] Flags, int Peers);
internal sealed record LightQualityRow(string Path, LightAssessment Assessment, int? Stars, double? Fwhm, double? CenterDrop)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Description => string.IsNullOrEmpty(Assessment.Reason)
        ? Assessment.Status
        : $"{Assessment.Status} · {Assessment.Reason}";
    public string Measurements => Stars.HasValue
        ? string.Join("  ·  ", new[]
        {
            $"{Stars} stars",
            Fwhm.HasValue ? $"FWHM {Fwhm:F2} px" : null,
            CenterDrop.HasValue ? $"Outer − center {CenterDrop:F2} ADU" : null,
            $"{Assessment.Peers} in field"
        }.Where(text => text is not null))
        : string.Empty;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LightQualityRequest))]
[JsonSerializable(typeof(JsonElement[]))]
[JsonSerializable(typeof(LightAssessment[]))]
internal sealed partial class LightQualityJson : JsonSerializerContext;

internal static class LightQualityService
{
    internal static bool IsAvailable { get; } = CheckExports();

    private static bool CheckExports()
    {
        if (!NativeLibrary.TryLoad("seiza_cabi", typeof(NativeMethods).Assembly, null, out nint library))
            return false;
        try
        {
            return NativeLibrary.TryGetExport(library, "seiza_measure_light_quality_json", out _) &&
                NativeLibrary.TryGetExport(library, "seiza_classify_light_quality_json", out _);
        }
        finally { NativeLibrary.Free(library); }
    }

    internal static Task<LightQualityRow[]> ReviewAsync(
        IReadOnlyList<string> paths, IReadOnlyDictionary<string, string?> filters,
        IProgress<int>? progress, CancellationToken cancellationToken, Func<string, string?>? panelForPath = null) =>
        Task.Run(() => Review(paths, filters, progress, panelForPath, cancellationToken), cancellationToken);

    private static LightQualityRow[] Review(
        IReadOnlyList<string> paths, IReadOnlyDictionary<string, string?> filters,
        IProgress<int>? progress, Func<string, string?>? panelForPath, CancellationToken cancellationToken)
    {
        var rows = new LightQualityRow[paths.Count];
        var measurements = new List<JsonElement>();
        var indices = new List<int>();
        var json = LightQualityJson.Default;
        for (int i = 0; i < paths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = paths[i];
            var request = new LightQualityRequest(path, new(filters.GetValueOrDefault(path), panelForPath?.Invoke(path)));
            string input = JsonSerializer.Serialize(request, json.LightQualityRequest);
            nint result = NativeMethods.MeasureLightQuality(input, out nint error);
            if (result == 0)
            {
                string message = NativeString.TakeOwned(error, "Could not read this light.");
                rows[i] = new(path, new("Unscored", message, [], 0), null, null, null);
            }
            else
            {
                using var doc = JsonDocument.Parse(NativeString.TakeOwned(result, ""));
                measurements.Add(doc.RootElement.Clone());
                indices.Add(i);
            }
            progress?.Report(i + 1);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (measurements.Count == 0) return rows;
        string batch = JsonSerializer.Serialize(measurements.ToArray(), json.JsonElementArray);
        nint response = NativeMethods.ClassifyLightQuality(batch, out nint failure);
        if (response == 0) throw NativeString.TakeError(failure, "Could not compare the lights.");
        var assessments = JsonSerializer.Deserialize(NativeString.TakeOwned(response, ""), json.LightAssessmentArray);
        if (assessments?.Length != measurements.Count)
            throw new SeizaCoreException("Incomplete light quality results.");
        for (int j = 0; j < indices.Count; j++)
        {
            int i = indices[j];
            var metrics = measurements[j].GetProperty("metrics");
            rows[i] = new(paths[i], assessments[j], (int)metrics.GetProperty("stars").GetDouble(),
                Number(metrics, "fwhm"), Number(metrics, "centerDrop"));
        }
        return rows;
    }

    private static double? Number(JsonElement metrics, string name) =>
        metrics.GetProperty(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;
}
