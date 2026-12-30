using System.Text.Json;
using Seiza.App.Models;
using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class AiProcessingTests
{
    [Fact]
    public void RecipeClipboardAndHistoryKeepAiSettingsButNativeStretchDoesNotReapplyThem()
    {
        var ai = new AiProcessing { Model = "noise-test", Backend = "directml", DeviceId = 1, Precision = "f16", Tile = 512, High = 0.4, Low = 0.7, Scale = 8 };
        var processing = new FitsImageProcessingConfiguration(FitsStretchStack.Default, null, ai: new(ai));
        var copied = FitsImageProcessingConfiguration.FromClipboardJson(processing.ToClipboardJson());
        Assert.Equal(processing, copied);
        Assert.Equal(ai, copied.Clone(true).Ai!.Noise);
        using var native = JsonDocument.Parse(processing.ToJson());
        Assert.False(native.RootElement.TryGetProperty("aiNoiseReduction", out _));
        var history = new FitsImageProcessingHistory();
        history.Replace(processing);
        Assert.True(history.Undo());
        Assert.Null(history.Current.Ai);
        Assert.True(history.Redo());
        Assert.Equal(ai, history.Current.Ai!.Noise);
    }

    [Fact]
    public void InvalidStrengthCannotBePastedOrSaved()
    {
        var processing = new FitsImageProcessingConfiguration(FitsStretchStack.Default, null, ai: new(new AiProcessing { High = double.NaN }));
        Assert.Throws<InvalidOperationException>(() => processing.ToClipboardJson());
        var valid = new FitsImageProcessingConfiguration(FitsStretchStack.Default, null, ai: new(new AiProcessing()));
        Assert.Throws<FormatException>(() => FitsImageProcessingConfiguration.FromClipboardJson(valid.ToClipboardJson().Replace("\"high\": 1", "\"high\": 2")));
    }

    [Fact]
    public void RectangleHandlesReverseDraggingAndClampsToSourceCoordinates()
    {
        Assert.Equal(new ProcessingRegion(5, 10, 15, 20), ProcessingRegion.FromDrag(20, 30, 5, 10, 100, 80));
        Assert.Equal(new ProcessingRegion(0, 0, 100, 80), ProcessingRegion.FromDrag(-30, -50, 120, 90, 100, 80));
        Assert.Equal(new ProcessingRegion(0, 0, 20, 10), ProcessingRegion.Center(20, 10));
    }

    [Fact]
    public void CacheEvictsLeastRecentlyUsedAndDisposesReplacedNativeResources()
    {
        using var cache = new ProcessingResultCache<string, Resource>(2, 100);
        var a = new Resource(); var b = new Resource(); var c = new Resource();
        Assert.True(cache.Add("a", a, 40));
        Assert.True(cache.Add("b", b, 40));
        Assert.Same(a, cache.Find("a"));
        Assert.True(cache.Add("c", c, 40));
        Assert.True(b.Disposed);
        Assert.False(a.Disposed);
        var replacement = new Resource();
        Assert.True(cache.Add("a", replacement, 70));
        Assert.True(a.Disposed);
        Assert.True(c.Disposed);
        Assert.Null(cache.Find("c"));
    }

    [Fact]
    public void OversizedResultsStayOwnedByCallerAndDoNotEvictUsefulPreview()
    {
        using var cache = new ProcessingResultCache<string, Resource>(2, 100);
        var small = new Resource(); var large = new Resource();
        cache.Add("preview", small, 20);
        Assert.False(cache.Add("full", large, 101));
        Assert.False(large.Disposed);
        Assert.Same(small, cache.Find("preview"));
        cache.Dispose();
        Assert.True(small.Disposed);
    }

    private sealed class Resource : IDisposable
    {
        internal bool Disposed;
        public void Dispose() => Disposed = true;
    }
}

public sealed class AiFileToolTests
{
    [Fact]
    public void StarRemovalRequestsFourLayersAndPassesRetentionShares()
    {
        var settings = new AiFileToolSettings(AiFileTool.Starless, Halos: 0.25, Galaxies: 1);
        using var result = new AiFileModelResult(settings);
        using var request = JsonDocument.Parse(result.Request(settings));
        var outputs = request.RootElement.GetProperty("outputs");
        Assert.Equal(4, outputs.EnumerateObject().Count());
        Assert.Equal("diffraction-spikes.fits", Path.GetFileName(outputs.GetProperty("spikes").GetString()));
        Assert.Equal("galaxies.fits", Path.GetFileName(outputs.GetProperty("galaxies").GetString()));
        Assert.Equal(0.25, request.RootElement.GetProperty("kept").GetProperty("halos").GetDouble());
        Assert.Equal(1, request.RootElement.GetProperty("kept").GetProperty("galaxies").GetDouble());
    }

    [Fact]
    public void SeveralOutputsPublishTogetherInANewFolderAndNeverPartially()
    {
        string parent = Directory.CreateTempSubdirectory("seiza-layers-test-").FullName;
        try
        {
            using var result = new AiFileModelResult(new(AiFileTool.Starless));
            var image = new AiPreparedImage(result.PathFor(AiFileLayer.Starless), result.Layers.ToDictionary(layer => layer, result.PathFor), []);
            string original = Path.Combine(parent, "M31.fits"), existing = Path.Combine(parent, "M31-star-removal");
            File.WriteAllText(original, "input");
            Directory.CreateDirectory(existing);
            File.WriteAllText(Path.Combine(existing, "prior.fits"), "prior");
            foreach (var layer in result.Layers.Take(3)) File.WriteAllText(result.PathFor(layer), layer.ToString());
            Assert.Throws<FileNotFoundException>(() => image.SaveOutputs(result.Layers, original, parent, CancellationToken.None));
            Assert.Throws<OperationCanceledException>(() => image.SaveOutputs([AiFileLayer.Stars], original, parent, new CancellationToken(true)));
            Assert.Equal([existing, original], Directory.GetFileSystemEntries(parent).Order());
            File.WriteAllText(result.PathFor(AiFileLayer.Galaxies), "galaxies");
            var saved = image.SaveOutputs([AiFileLayer.Starless, AiFileLayer.Spikes], original, parent, CancellationToken.None);
            Assert.Equal(["starless.fits", "diffraction-spikes.fits"], saved.Select(Path.GetFileName));
            Assert.All(saved, file => Assert.Equal(Path.Combine(parent, "M31-star-removal 2"), Path.GetDirectoryName(file)));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(parent, "M31-star-removal 2")).Length);
            Assert.Equal("prior", File.ReadAllText(Path.Combine(existing, "prior.fits")));

            string sharpened = Path.Combine(parent, "sharpened-input.fits");
            File.WriteAllText(sharpened, "sharp");
            var mixed = image with { Files = new Dictionary<AiFileLayer, string>(image.Files) { [AiFileLayer.Sharpened] = sharpened } };
            saved = mixed.SaveOutputs([AiFileLayer.Sharpened, AiFileLayer.Stars], original, parent, CancellationToken.None);
            Assert.Equal("M31-outputs", Path.GetFileName(Path.GetDirectoryName(saved[0])));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public void SavingOneOutputProtectsTheSourceAndTheWorkingFiles()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var result = new AiFileModelResult(new(AiFileTool.Starless));
            foreach (var layer in result.Layers) File.WriteAllText(result.PathFor(layer), layer.ToString());
            string spikes = result.PathFor(AiFileLayer.Spikes), source = Path.Combine(root, "M31.fits"), target = Path.Combine(root, "copy.fits");
            File.WriteAllText(source, "input");
            var image = new AiPreparedImage(spikes, result.Layers.ToDictionary(layer => layer, result.PathFor), []);
            Assert.Throws<IOException>(() => image.Save(source, source, CancellationToken.None));
            Assert.Throws<IOException>(() => image.Save(source, result.PathFor(AiFileLayer.Stars), CancellationToken.None));
            Assert.Throws<OperationCanceledException>(() => image.Save(source, target, new CancellationToken(true)));
            Assert.False(File.Exists(target));
            image.Save(source, target, CancellationToken.None);
            Assert.Equal("Spikes", File.ReadAllText(target));
            Assert.Equal("input", File.ReadAllText(source));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CacheKeysCoverSourceSettingsModelVersionDeviceAndCatalog()
    {
        var settings = new AiFileToolSettings(AiFileTool.Starless, Halos: 0.1);
        string Key(string source = "image", AiFileToolSettings? options = null, string card = "card",
            string version = "1", string backend = "cpu", string catalog = "catalog") =>
            AiFileResultCache.Key(source, ".fits", options ?? settings, card, version, backend, 256, catalog);
        string key = Key();
        Assert.Equal(key, Key(options: settings with { }));
        Assert.NotEqual(key, Key(source: "changed"));
        Assert.NotEqual(key, Key(options: settings with { Halos = 0.2 }));
        Assert.NotEqual(key, Key(options: new AiFileToolSettings(AiFileTool.Sharpen)));
        Assert.NotEqual(key, Key(card: "replacement"));
        Assert.NotEqual(key, Key(version: "2"));
        Assert.NotEqual(key, Key(backend: "directml"));
        Assert.NotEqual(key, Key(catalog: "updated"));
    }

    [Fact]
    public void RestartRestoresAllLayersAndNotesButRejectsCorruptionAndPartialResults()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var settings = new AiFileToolSettings(AiFileTool.Starless);
            string key = new('A', 64);
            var cache = new AiFileResultCache(root);
            using (var result = new AiFileModelResult(settings))
            {
                result.Notes = ["no objects"];
                foreach (var item in result.Layers) File.WriteAllText(result.PathFor(item), item.ToString());
                cache.Store(key, result, CancellationToken.None);
            }
            var next = new AiFileResultCache(root);
            using var loaded = next.Read(key, settings, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal("no objects", Assert.Single(loaded.Notes));
            foreach (var item in loaded.Layers) Assert.Equal(item.ToString(), File.ReadAllText(loaded.PathFor(item)));

            string spikes = Path.Combine(root, key, "diffraction-spikes.fits");
            File.WriteAllText(spikes, "broken");
            Assert.Null(next.Read(key, settings, CancellationToken.None));
            File.Delete(spikes);
            Assert.Null(next.Read(key, settings, CancellationToken.None));
            Assert.Equal("Spikes", File.ReadAllText(loaded.PathFor(AiFileLayer.Spikes)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LruEvictionLeavesWorkingFilesUsable()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string key = new('A', 64), other = new('B', 64);
            var cache = new AiFileResultCache(root, capacity: 1);
            using var result = new AiFileModelResult(new(AiFileTool.Starless));
            foreach (var item in result.Layers) File.WriteAllText(result.PathFor(item), item.ToString());
            cache.Store(key, result, CancellationToken.None);
            Directory.SetLastWriteTimeUtc(Path.Combine(root, key), DateTime.UtcNow.AddDays(-1));
            cache.Store(other, result, CancellationToken.None);
            Assert.False(Directory.Exists(Path.Combine(root, key)));
            Assert.True(Directory.Exists(Path.Combine(root, other)));
            Assert.Equal("Spikes", File.ReadAllText(result.PathFor(AiFileLayer.Spikes)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CanceledIncompleteAndOversizedRunsDoNotEnterTheCache()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string key = new('C', 64);
            var cache = new AiFileResultCache(root);
            using var result = new AiFileModelResult(new(AiFileTool.Sharpen));
            cache.Store(key, result, CancellationToken.None);
            Assert.Empty(Directory.GetFileSystemEntries(root));
            File.WriteAllText(result.PathFor(AiFileLayer.Sharpened), "sharpened");
            Assert.Throws<OperationCanceledException>(() => cache.Store(key, result, new CancellationToken(true)));
            new AiFileResultCache(root, budget: 3).Store(key, result, CancellationToken.None);
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

public sealed class AiProcessingStackTests
{
    private static readonly ProcessingRegion Region = new(5, 6, 70, 80);
    private static readonly AiFileToolSettings Sharpen = new(AiFileTool.Sharpen, Stars: 0.4, Detail: 0.3);
    private static readonly AiFileToolSettings Split = new(AiFileTool.Starless, Backend: "cpu", Halos: 0.2, Galaxies: 0);
    private static readonly AiProcessingStack Full = new(new AiProcessing(), Sharpen, Split, AiFileLayer.Galaxies);

    private static FitsImageProcessingConfiguration Recipe(AiProcessingStack? stack) => new(FitsStretchStack.Default, null, ai: stack);

    [Fact]
    public void RecipesKeepEveryStageAndTheOutputButNativeRenderingSeesNone()
    {
        var copied = FitsImageProcessingConfiguration.FromClipboardJson(Recipe(Full).ToClipboardJson());
        Assert.Equal(Full, copied.Ai);
        Assert.Equal(Recipe(Full), copied);
        using var native = JsonDocument.Parse(Recipe(Full).ToJson());
        Assert.DoesNotContain(native.RootElement.EnumerateObject(), item => item.Name.StartsWith("ai", StringComparison.Ordinal));
        using var saved = JsonDocument.Parse(Recipe(Full).ToClipboardJson());
        var processing = saved.RootElement.GetProperty("processing");
        Assert.Equal("galaxies", processing.GetProperty("aiLayer").GetString());
        Assert.Equal("""{"tool":"sharpen","stars":0.4,"detail":0.3}""", Compact(processing.GetProperty("aiSharpen")));
        Assert.Equal("""{"tool":"starless","backend":"cpu","halos":0.2,"galaxies":0}""", Compact(processing.GetProperty("aiStarRemoval")));
        Assert.DoesNotContain("region", saved.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);

        static string Compact(JsonElement value) => System.Text.Json.Nodes.JsonNode.Parse(value.GetRawText())!.ToJsonString();
    }

    [Fact]
    public void RecipesFromTheMacAppAndOlderVersionsLoad()
    {
        static AiProcessingStack? Read(string ai) => FitsImageProcessingConfiguration.FromClipboardJson(
            $$$"""{"schema":"org.seiza.image-processing","version":1,"processing":{"stretch":[{"model":{"type":"auto-mtf"}}]{{{ai}}}}}""").Ai;
        Assert.Null(Read(""));
        Assert.Equal(new AiProcessingStack(new AiProcessing { High = 0.5 }), Read(""","aiNoiseReduction":{"high":0.5,"low":1,"scale":5}"""));
        Assert.Equal(new AiProcessingStack(StarRemoval: new(AiFileTool.Starless, Halos: 0.5), Layer: AiFileLayer.Spikes),
            Read(""","aiLayer":"spikes","aiStarRemoval":{"halos":0.5,"tool":"starless"}"""));
        foreach (string invalid in new[]
        {
            ""","aiLayer":"stars" """, ""","aiLayer":"sharpened","aiStarRemoval":{"tool":"starless"}""",
            ""","aiSharpen":{"tool":"starless"}""", ""","aiSharpen":{"tool":"sharpen","stars":0}""",
            ""","aiStarRemoval":{"tool":"starless","galaxies":2}""", ""","aiStarRemoval":{"tool":"starless","backend":"coreml-gpu"}""",
            ""","aiStarRemoval":{"tool":"other"}""", ""","aiSharpen":true""",
        })
            Assert.Throws<FormatException>(() => Read(invalid));
    }

    [Fact]
    public void EmptyStacksMeanNoAiAndHistoryRestoresStages()
    {
        Assert.Null(Recipe(new()).Ai);
        var history = new FitsImageProcessingHistory();
        history.Replace(Recipe(new(Sharpen: Sharpen)));
        history.Replace(Recipe(Full));
        Assert.True(history.Undo());
        Assert.Equal(new AiProcessingStack(Sharpen: Sharpen), history.Current.Ai);
        Assert.True(history.Undo());
        Assert.Null(history.Current.Ai);
        Assert.True(history.Redo());
        Assert.True(history.Redo());
        Assert.Equal(Full, history.Current.Ai);
    }

    [Fact]
    public void RectanglePreviewsKeepFullFieldInputsAndNeverChangeFullImageStages()
    {
        // Sharpen alone previews the rectangle. Before star removal it covers the field.
        Assert.Equal([(Sharpen, Region)], new AiProcessingStack(Sharpen: Sharpen).FileStages(Region));
        Assert.Equal([(Sharpen, null), (Split, Region)], Full.FileStages(Region));
        Assert.Equal([(Sharpen, null), (Split, null)], Full.FileStages(null));
        // Only a transient preview of stars or spikes may skip galaxy separation.
        var stars = Full with { Layer = AiFileLayer.Stars };
        Assert.Equal((Split with { Galaxies = 1 }, Region), stars.FileStages(Region).Last());
        Assert.Equal((Split, null), stars.FileStages(null).Last());
        Assert.All([AiFileTool.Sharpen, AiFileTool.Starless], tool =>
        {
            using var request = JsonDocument.Parse(new AiFileToolSettings(tool).Request("out", region: Region));
            Assert.Equal([5, 6, 70, 80], request.RootElement.GetProperty("region").EnumerateObject().Select(item => item.Value.GetInt32()));
            using var full = JsonDocument.Parse(new AiFileToolSettings(tool).Request("out"));
            Assert.False(full.RootElement.TryGetProperty("region", out _));
        });
    }

    [Fact]
    public void ExportsRunOnlyTheStagesTheyNeed()
    {
        Assert.Equal(AiFileLayer.Denoised, Full.Output);
        Assert.Equal(AiFileLayer.Galaxies, (Full with { Noise = null }).Output);
        Assert.Equal(AiFileLayer.Sharpened, new AiProcessingStack(Sharpen: Sharpen).Output);
        Assert.Equal([AiFileLayer.Sharpened, AiFileLayer.Starless, AiFileLayer.Stars, AiFileLayer.Spikes, AiFileLayer.Galaxies, AiFileLayer.Denoised],
            Full.AvailableOutputs);
        Assert.Equal(new AiProcessingStack(Sharpen: Sharpen), Full.Exporting([AiFileLayer.Sharpened]));
        Assert.Equal(Full with { Noise = null, Layer = AiFileLayer.Stars }, Full.Exporting([AiFileLayer.Spikes, AiFileLayer.Stars]));
        // Noise reduction keeps the viewed layer even when another layer is saved with it.
        Assert.Equal(Full, Full.Exporting([AiFileLayer.Stars, AiFileLayer.Denoised]));
        Assert.Throws<InvalidOperationException>(() => Full.Exporting([]));
        Assert.Throws<InvalidOperationException>(() => new AiProcessingStack(Sharpen: Sharpen).Exporting([AiFileLayer.Stars]));
    }

    [Fact]
    public void AFinishedSplitServesStarsAndSpikesOnlyForTheSameRectangle()
    {
        var source = new FileStamp("A", 1, 2, null);
        var ran = new AiProcessingService.WorkingKey(source, Split, Region, "model");
        var stars = ran with { Settings = Split with { Galaxies = 1 } };
        Assert.True(ran.Satisfies(ran with { }, AiFileLayer.Galaxies));
        Assert.True(ran.Satisfies(stars, AiFileLayer.Stars));
        Assert.True(ran.Satisfies(stars, AiFileLayer.Spikes));
        Assert.False(ran.Satisfies(stars, AiFileLayer.Starless));
        Assert.False(ran.Satisfies(stars with { Region = Region with { X = 0 } }, AiFileLayer.Stars));
        Assert.False(ran.Satisfies(stars with { Settings = stars.Settings with { Halos = 1 } }, AiFileLayer.Stars));
        Assert.False(ran.Satisfies(stars with { Identity = "replaced" }, AiFileLayer.Stars));
        Assert.False((ran with { Region = null }).Satisfies(stars with { Region = null }, AiFileLayer.Stars));
    }
}
