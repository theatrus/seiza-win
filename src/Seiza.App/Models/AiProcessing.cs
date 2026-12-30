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

internal enum AiFileLayer { Starless, Stars, Spikes, Galaxies, Sharpened, Denoised }

/// <summary>Sharpen, then star removal, then noise reduction on the selected layer.</summary>
internal sealed record AiProcessingStack(AiProcessing? Noise = null, AiFileToolSettings? Sharpen = null,
    AiFileToolSettings? StarRemoval = null, AiFileLayer Layer = AiFileLayer.Starless)
{
    internal bool IsEmpty => Noise is null && Sharpen is null && StarRemoval is null;

    internal AiFileLayer Output => Noise is not null ? AiFileLayer.Denoised
        : StarRemoval is null ? AiFileLayer.Sharpened : Layer;

    internal IReadOnlyList<AiFileLayer> AvailableOutputs =>
        [.. Sharpen?.Layers ?? [], .. StarRemoval?.Layers ?? [], .. Noise is null ? Array.Empty<AiFileLayer>() : [AiFileLayer.Denoised]];

    internal string? ValidationMessage =>
        Sharpen is { Tool: not AiFileTool.Sharpen } || StarRemoval is { Tool: not AiFileTool.Starless } ||
        !(StarRemoval?.Layers.Contains(Layer) ?? Layer == AiFileLayer.Starless)
            ? "Invalid AI processing stage or layer."
            : Sharpen?.ValidationMessage ?? StarRemoval?.ValidationMessage ?? Noise?.ValidationMessage;

    internal static bool IndependentOfGalaxies(AiFileLayer layer) => layer is AiFileLayer.Stars or AiFileLayer.Spikes;

    internal IEnumerable<(AiFileToolSettings Settings, ProcessingRegion? Region)> FileStages(ProcessingRegion? region)
    {
        // The star fit must see consistent inputs across the entire field.
        if (Sharpen is not null) yield return (Sharpen, StarRemoval is null ? region : null);
        if (StarRemoval is not null)
            // Stars and spikes do not depend on galaxy retention. Only a transient
            // preview of those layers can skip galaxy separation.
            yield return (region is not null && IndependentOfGalaxies(Layer) ? StarRemoval with { Galaxies = 1 } : StarRemoval, region);
    }

    /// <summary>The shortest pipeline that produces every requested full-size file.
    /// Noise reduction uses the layer being viewed, even when it isn't exported itself.</summary>
    internal AiProcessingStack Exporting(IReadOnlyCollection<AiFileLayer> outputs)
    {
        if (outputs.Count == 0 || outputs.Any(item => !AvailableOutputs.Contains(item)))
            throw new InvalidOperationException("Choose an available FITS output.");
        var request = this;
        if (!outputs.Contains(AiFileLayer.Denoised))
        {
            var split = StarRemoval?.Layers.Where(outputs.Contains).ToArray() ?? [];
            request = split.Length > 0 ? this with { Noise = null, Layer = split[0] }
                : this with { Noise = null, StarRemoval = null, Layer = AiFileLayer.Starless };
        }
        if (request.ValidationMessage is { } message) throw new InvalidOperationException(message);
        return request;
    }

    // The recipe keys are shared with the Mac app. The preview rectangle is never written.
    internal void WriteJson(Utf8JsonWriter writer)
    {
        if (Noise is not null) { writer.WritePropertyName("aiNoiseReduction"); Noise.WriteJson(writer); }
        if (Sharpen is not null) { writer.WritePropertyName("aiSharpen"); Sharpen.WriteJson(writer); }
        if (StarRemoval is not null) { writer.WritePropertyName("aiStarRemoval"); StarRemoval.WriteJson(writer); }
        if (Layer != AiFileLayer.Starless) writer.WriteString("aiLayer", Layer.ToString().ToLowerInvariant());
    }

    internal static AiProcessingStack? ReadJson(JsonElement root)
    {
        static JsonElement? Find(JsonElement root, string key) =>
            root.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
        var stack = new AiProcessingStack(
            Find(root, "aiNoiseReduction") is { } noise ? AiProcessing.ReadJson(noise) : null,
            Find(root, "aiSharpen") is { } sharpen ? AiFileToolSettings.ReadJson(sharpen) : null,
            Find(root, "aiStarRemoval") is { } split ? AiFileToolSettings.ReadJson(split) : null,
            Find(root, "aiLayer") is not { } layer ? AiFileLayer.Starless : layer.GetString() switch
            {
                "starless" => AiFileLayer.Starless,
                "stars" => AiFileLayer.Stars,
                "spikes" => AiFileLayer.Spikes,
                "galaxies" => AiFileLayer.Galaxies,
                _ => throw new FormatException("This AI output layer is not supported."),
            });
        return stack.IsEmpty && stack.Layer == AiFileLayer.Starless ? null : stack;
    }
}

internal sealed record AiFileToolSettings(AiFileTool Tool, string? Backend = null,
    double? Halos = null, double? Galaxies = null, double? Stars = null, double? Detail = null)
{
    internal string TaskName => Tool == AiFileTool.Starless ? "starless" : "sharpen";
    internal string ModelName => Tool == AiFileTool.Starless ? "starless-v1-x74" : "sharpen-v1-s102";

    internal AiFileLayer[] Layers => Tool == AiFileTool.Sharpen ? [AiFileLayer.Sharpened]
        : [AiFileLayer.Starless, AiFileLayer.Stars, AiFileLayer.Spikes, AiFileLayer.Galaxies];

    internal static string Title(AiFileLayer layer) => layer == AiFileLayer.Spikes ? "Diffraction spikes" : layer.ToString();

    internal string? ValidationMessage => Backend is not (null or "cpu") ? "Choose Automatic or CPU for this AI model."
        : new[] { Halos, Galaxies }.Any(value => value is { } share && !(share is >= 0 and <= 1))
            ? "Halos and galaxies to keep must be between 0 and 1."
        : new[] { Stars, Detail }.Any(value => value is { } width && !(width is > 0 and <= 1))
            ? "Star and detail widths must be greater than 0 and at most 1." : null;

    internal void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("tool", TaskName);
        if (Backend is not null) writer.WriteString("backend", Backend);
        if (Halos is { } halos) writer.WriteNumber("halos", halos);
        if (Galaxies is { } galaxies) writer.WriteNumber("galaxies", galaxies);
        if (Stars is { } stars) writer.WriteNumber("stars", stars);
        if (Detail is { } detail) writer.WriteNumber("detail", detail);
        writer.WriteEndObject();
    }

    internal static AiFileToolSettings ReadJson(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("tool", out var tool))
            throw new FormatException("Invalid AI processing settings.");
        double? Number(string key) => value.TryGetProperty(key, out var number) && number.ValueKind != JsonValueKind.Null
            ? number.GetDouble() : null;
        return new(tool.GetString() switch
        {
            "starless" => AiFileTool.Starless,
            "sharpen" => AiFileTool.Sharpen,
            _ => throw new FormatException("This AI processing tool is not supported."),
        }, value.TryGetProperty("backend", out var backend) ? backend.GetString() : null,
            Number("halos"), Number("galaxies"), Number("stars"), Number("detail"));
    }

    internal static string FileName(AiFileLayer layer) => layer == AiFileLayer.Spikes
        ? "diffraction-spikes.fits" : layer.ToString().ToLowerInvariant() + ".fits";

    internal string Request(string outputDirectory, CatalogStatus? catalog = null, ProcessingRegion? region = null)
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
                if (catalog.StarCatalog is { Available: true, Path: { } stars }) sources["starData"] = stars;
                if (catalog.Objects is { Available: true, Path: { } objects }) sources["objects"] = objects;
                request["sources"] = sources;
            }
        }
        if (region is not null)
            request["region"] = new JsonObject { ["x"] = region.X, ["y"] = region.Y, ["width"] = region.Width, ["height"] = region.Height };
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
