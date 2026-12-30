using Seiza.App.Interop;
using Seiza.App.Models;

namespace Seiza.App.Services;

/// <summary>The linear files one pipeline run produced. Valid while ImageRenderService holds its gate.</summary>
internal sealed record AiPreparedImage(string Path, IReadOnlyDictionary<AiFileLayer, string> Files, IReadOnlyList<string> Notes)
{
    internal void Save(string original, string destination, CancellationToken token)
    {
        void ProtectSource()
        {
            if (Files.Values.Prepend(original).Any(file => StackSourceIdentity.RefersToSameFile(file, destination)))
                throw new IOException("Choose a separate destination for the processed image.");
        }
        ProtectSource();
        AtomicOutputFile.Write(destination, staging => File.Copy(Path, staging, overwrite: true), ProtectSource, token);
    }

    /// <summary>Publishes the outputs together in a new folder. An existing folder is never touched.</summary>
    internal IReadOnlyList<string> SaveOutputs(IReadOnlyCollection<AiFileLayer> outputs, string original, string parent, CancellationToken token)
    {
        if (outputs.Count == 0) throw new InvalidOperationException("Choose a FITS output.");
        string staging = System.IO.Path.Combine(parent, $".seiza-layers-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var output in outputs)
            {
                token.ThrowIfCancellationRequested();
                File.Copy(Files[output], System.IO.Path.Combine(staging, AiFileToolSettings.FileName(output)));
            }
            string name = System.IO.Path.GetFileNameWithoutExtension(original) +
                (outputs.Any(item => item is AiFileLayer.Sharpened or AiFileLayer.Denoised) ? "-outputs" : "-star-removal");
            string target = System.IO.Path.Combine(parent, name);
            for (int suffix = 2; System.IO.Path.Exists(target); suffix++)
                target = System.IO.Path.Combine(parent, $"{name} {suffix}");
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
            return [.. outputs.Select(output => System.IO.Path.Combine(target, AiFileToolSettings.FileName(output)))];
        }
        finally { RestorationService.DeleteStagingDirectory(staging); }
    }
}

/// <summary>Called under ImageRenderService's gate, which also protects cached file readers.</summary>
internal static class AiProcessingService
{
    private static readonly ProcessingResultCache<InferenceKey, SafeRestorationHandle> Results = new(2, 384L * 1024 * 1024);
    private static readonly string Folder = Path.Combine(RestorationService.DataDirectory, "Processing", Guid.NewGuid().ToString("N"));
    private static string? _automaticModel;
    private static BlendKey? _blend;
    // A stretch drag or layer switch must not reopen a model or recopy the
    // whole layer set. Keep one working set per stage.
    private static readonly Dictionary<AiFileTool, (WorkingKey Key, AiFileModelResult Result)> Working = [];
    private static readonly string Output = Path.Combine(Folder, "linear.fits");

    static AiProcessingService() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        RestorationService.DeleteStagingDirectory(Folder);
        foreach (var (_, result) in Working.Values) result.Dispose();
    };

    internal static void RefreshAutomaticModel() => _automaticModel = null;

    internal sealed record WorkingKey(FileStamp Source, AiFileToolSettings Settings, ProcessingRegion? Region, string Identity)
    {
        /// <summary>A split already computed for Starless or Galaxies also contains the
        /// exact stars and spikes for the same rectangle.</summary>
        internal bool Satisfies(WorkingKey requested, AiFileLayer layer) => this == requested ||
            (requested.Region is not null && requested.Settings.Tool == AiFileTool.Starless && AiProcessingStack.IndependentOfGalaxies(layer) &&
             this == requested with { Settings = requested.Settings with { Galaxies = Settings.Galaxies } });
    }
    private sealed record InferenceKey(FileStamp Source, string Model, string ModelFiles,
        RestorationOptions Options, ProcessingRegion? Region);
    private sealed record BlendKey(InferenceKey Inference, RestorationBands Bands);

    internal static async Task<AiPreparedImage> PrepareAsync(string path, AiProcessingStack stack, ProcessingRegion? region,
        IProgress<RestorationProgress>? progress, CancellationToken token)
    {
        if (stack.ValidationMessage is { } validation) throw new InvalidOperationException(validation);
        progress ??= new InlineProgress<RestorationProgress>(_ => { });
        var files = new Dictionary<AiFileLayer, string>();
        var notes = new List<string>();
        foreach (var (settings, stageRegion) in stack.FileStages(region))
        {
            var result = await ProcessFileAsync(path, settings, stageRegion, stack.Layer, progress, token).ConfigureAwait(false);
            foreach (var layer in result.Layers) files[layer] = result.PathFor(layer);
            notes.AddRange(result.Notes);
            path = result.PathFor(settings.Tool == AiFileTool.Sharpen ? AiFileLayer.Sharpened : stack.Layer);
        }
        if (stack.Noise is { } noise)
            files[AiFileLayer.Denoised] = path = await DenoiseAsync(path, noise, region, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(path, files, [.. notes.Distinct()]);
    }

    private static async Task<AiFileModelResult> ProcessFileAsync(string path, AiFileToolSettings settings, ProcessingRegion? region,
        AiFileLayer layer, IProgress<RestorationProgress> progress, CancellationToken token)
    {
        var source = FileStamp.Read(path);
        var run = await RestorationService.ResolveFileToolAsync(settings, progress, token).ConfigureAwait(false);
        var key = new WorkingKey(source, settings, region, run.Identity);
        if (Working.TryGetValue(settings.Tool, out var previous) && previous.Key.Satisfies(key, layer))
        {
            progress.Report(new("Using cached AI result"));
            return previous.Result;
        }
        var result = await RestorationService.ProcessFileAsync(path, source, run, region, progress, token).ConfigureAwait(false);
        if (Working.Remove(settings.Tool, out previous)) previous.Result.Dispose();
        Working[settings.Tool] = (key, result);
        return result;
    }

    private static async Task<string> DenoiseAsync(string path, AiProcessing settings, ProcessingRegion? region,
        IProgress<RestorationProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!RestorationRuntime.CanLoad) await RestorationRuntime.InstallAsync(progress, token).ConfigureAwait(false);
        var models = await RestorationService.ListAsync().ConfigureAwait(false);
        string? name = settings.Model ?? _automaticModel;
        if (name is null)
        {
            try { name = (await RestorationService.FetchCatalogAsync(token).ConfigureAwait(false)).Recommended; }
            catch (Exception error) when (error is SeizaCoreException or IOException or System.Text.Json.JsonException && models.Count > 0 && !token.IsCancellationRequested) { name = models[0].Name; }
            _automaticModel = name;
        }
        var model = models.FirstOrDefault(model => model.Name == name)
            ?? await RestorationService.DownloadAsync(name, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        string ModelFiles() => RestorationService.ModelFiles(model);
        var options = new RestorationOptions(settings.Backend, settings.Precision, settings.Tile, settings.DeviceId);
        var source = FileStamp.Read(path);
        var key = new InferenceKey(source, model.CardHash, ModelFiles(), options, region);
        var bands = new RestorationBands(settings.High, settings.Low, settings.Scale);
        var blend = new BlendKey(key, bands);
        if (_blend == blend && File.Exists(Output))
        {
            progress.Report(new("Using cached AI result"));
            return Output;
        }

        SafeRestorationHandle? result = Results.Find(key);
        bool transient = false;
        if (result is null)
        {
            result = await RestorationService.RunProcessingAsync(path, model, options, region, progress, token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (source != FileStamp.Read(path)) throw new IOException("The source changed during AI processing. Try again with a stable image.");
                if (key.ModelFiles != ModelFiles()) throw new IOException("The model changed during AI processing. Try again.");
                var header = ImageSourceService.ReadHeader(path);
                long width = region?.Width ?? header.Headers["NAXIS1"].GetInt32();
                long height = region?.Height ?? header.Headers["NAXIS2"].GetInt32();
                int planes = header.Headers.TryGetValue("NAXIS3", out var channels) ? channels.GetInt32() : 1;
                transient = !Results.Add(key, result, checked(width * height * planes * 24));
            }
            catch { result.Dispose(); throw; }
        }
        else progress.Report(new("Using cached inference · applying noise strengths…"));

        try
        {
            Directory.CreateDirectory(Folder);
            _blend = null;
            await RestorationService.WriteProcessingAsync(result, bands, Output, region is not null ? path : null, token).ConfigureAwait(false);
            if (source != FileStamp.Read(path)) throw new IOException("The source changed during AI processing.");
            if (key.ModelFiles != ModelFiles()) throw new IOException("The model changed during AI processing. Try again.");
            _blend = blend;
            return Output;
        }
        finally { if (transient) result.Dispose(); }
    }
}
