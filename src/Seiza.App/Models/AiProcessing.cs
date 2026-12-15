using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Seiza.App.Models;

internal sealed record AiProcessing
{
    public string? Model { get; init; }
    public string? Backend { get; init; }
    public string? Precision { get; init; }
    public int? Tile { get; init; }
    public int? DeviceId { get; init; }
    public double High { get; init; } = 1;
    public double Low { get; init; } = 1;
    public double Scale { get; init; } = 5;

    [JsonIgnore]
    public string? ValidationMessage =>
        !double.IsFinite(High) || High is < 0 or > 1 || !double.IsFinite(Low) || Low is < 0 or > 1
            ? "Grain and mottle reduction must be between 0 and 1."
        : !double.IsFinite(Scale) || Scale is <= 0 or > 100 ? "Noise scale must be greater than 0 and at most 100 pixels."
        : Tile is <= 0 || DeviceId is < 0 ? "Tile size must be positive; device index cannot be negative."
        : Backend is not (null or "cpu" or "directml" or "cuda" or "tensorrt" or "tensorrt-rtx" or "webgpu")
            ? "Choose a supported AI backend."
        : Precision is not (null or "f32" or "f16") ? "Choose automatic, f32 or f16 precision." : null;

    internal void WriteJson(Utf8JsonWriter writer) => JsonSerializer.Serialize(writer, this, AiProcessingJsonContext.Default.AiProcessing);
    internal static AiProcessing ReadJson(JsonElement value) => value.Deserialize(AiProcessingJsonContext.Default.AiProcessing)
        ?? throw new FormatException("Invalid AI processing settings.");
}

internal enum AiFileTool { Starless, Sharpen }

internal enum AiFileLayer { Starless, Stars, Spikes, Galaxies, Sharpened }

internal sealed record AiFileToolSettings(AiFileTool Tool, string? Backend = null,
    double? Halos = null, double? Galaxies = null, double? Stars = null, double? Detail = null)
{
    internal string TaskName => Tool == AiFileTool.Starless ? "starless" : "sharpen";
    internal string ModelName => Tool == AiFileTool.Starless ? "starless-v1-x74" : "sharpen-v1-s102";

    internal AiFileLayer[] Layers => Tool == AiFileTool.Sharpen ? [AiFileLayer.Sharpened]
        : [AiFileLayer.Starless, AiFileLayer.Stars, AiFileLayer.Spikes, AiFileLayer.Galaxies];

    internal static string FileName(AiFileLayer layer) => layer == AiFileLayer.Spikes
        ? "diffraction-spikes.fits" : layer.ToString().ToLowerInvariant() + ".fits";

    internal string Request(string outputDirectory, CatalogStatus? catalog = null)
    {
        static void Add(JsonObject request, string key, double? value, bool allowZero)
        {
            if (value is not { } number) return;
            if (!double.IsFinite(number) || number is < 0 or > 1 || (!allowZero && number == 0))
                throw new ArgumentOutOfRangeException(key, "Choose a value in the slider's range.");
            request[key] = number;
        }

        var request = new JsonObject();
        if (Tool == AiFileTool.Sharpen)
        {
            Add(request, "stars", Stars, allowZero: false);
            Add(request, "rest", Detail, allowZero: false);
        }
        else
        {
            var outputs = new JsonObject();
            foreach (AiFileLayer layer in Layers)
                outputs[layer.ToString().ToLowerInvariant()] = Path.Combine(outputDirectory, FileName(layer));
            var kept = new JsonObject();
            Add(kept, "halos", Halos, allowZero: true);
            Add(kept, "galaxies", Galaxies, allowZero: true);
            request["outputs"] = outputs;
            request["kept"] = kept;
            if (catalog is not null)
            {
                var sources = new JsonObject();
                if (catalog.StarCatalog.Path is { } stars) sources["starData"] = stars;
                if (catalog.Objects.Path is { } objects) sources["objects"] = objects;
                request["sources"] = sources;
            }
        }
        return request.ToJsonString();
    }
}

// A preview is editor state, never an export crop or part of the saved recipe.
internal sealed record ProcessingRegion(int X, int Y, int Width, int Height)
{
    internal static ProcessingRegion Center(int width, int height) =>
        new((width - Math.Min(width, 768)) / 2, (height - Math.Min(height, 768)) / 2, Math.Min(width, 768), Math.Min(height, 768));

    internal static ProcessingRegion FromDrag(double x1, double y1, double x2, double y2, int width, int height)
    {
        int left = (int)Math.Clamp(Math.Floor(Math.Min(x1, x2)), 0, width - 1);
        int top = (int)Math.Clamp(Math.Floor(Math.Min(y1, y2)), 0, height - 1);
        int right = (int)Math.Clamp(Math.Ceiling(Math.Max(x1, x2)), left + 1, width);
        int bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(y1, y2)), top + 1, height);
        return new(left, top, right - left, bottom - top);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AiProcessing))]
internal sealed partial class AiProcessingJsonContext : JsonSerializerContext;
