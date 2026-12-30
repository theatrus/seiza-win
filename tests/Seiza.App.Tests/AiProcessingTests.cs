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
        var processing = new FitsImageProcessingConfiguration(FitsStretchStack.Default, null, ai: ai);
        var copied = FitsImageProcessingConfiguration.FromClipboardJson(processing.ToClipboardJson());
        Assert.Equal(processing, copied);
        Assert.Equal(ai, copied.Clone(true).Ai);
        using var native = JsonDocument.Parse(processing.ToJson());
        Assert.False(native.RootElement.TryGetProperty("aiNoiseReduction", out _));
        var history = new FitsImageProcessingHistory();
        history.Replace(processing);
        Assert.True(history.Undo());
        Assert.Null(history.Current.Ai);
        Assert.True(history.Redo());
        Assert.Equal(ai, history.Current.Ai);
    }

    [Fact]
    public void InvalidStrengthCannotBePastedOrSaved()
    {
        var processing = new FitsImageProcessingConfiguration(FitsStretchStack.Default, null, ai: new AiProcessing { High = double.NaN });
        Assert.Throws<InvalidOperationException>(() => processing.ToClipboardJson());
        var valid = new FitsImageProcessingConfiguration(FitsStretchStack.Default, null, ai: new AiProcessing());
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
    public void LayerPublicationKeepsExistingSetsAndDoesNotPublishAPartialSet()
    {
        string parent = Directory.CreateTempSubdirectory("seiza-layers-test-").FullName;
        try
        {
            var settings = new AiFileToolSettings(AiFileTool.Starless);
            using var result = new AiFileModelResult(settings);
            string existing = Path.Combine(parent, "output");
            Directory.CreateDirectory(existing);
            File.WriteAllText(Path.Combine(existing, "prior.fits"), "prior");
            foreach (var layer in result.Layers.Take(3)) File.WriteAllText(result.PathFor(layer), layer.ToString());
            Assert.Throws<FileNotFoundException>(() => result.SaveLayers(parent, "output", CancellationToken.None));
            Assert.Equal(existing, Assert.Single(Directory.GetFileSystemEntries(parent)));
            File.WriteAllText(result.PathFor(AiFileLayer.Galaxies), "galaxies");
            string saved = result.SaveLayers(parent, "output", CancellationToken.None);
            Assert.Equal(Path.Combine(parent, "output 2"), saved);
            Assert.Equal(4, Directory.GetFiles(saved).Length);
            Assert.Equal("prior", File.ReadAllText(Path.Combine(existing, "prior.fits")));
        }
        finally { Directory.Delete(parent, recursive: true); }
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
    public void LruEvictionAndClosingAnotherWindowLeaveLinearFitsSaveable()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string key = new('A', 64), other = new('B', 64);
            var cache = new AiFileResultCache(root, capacity: 1);
            var settings = new AiFileToolSettings(AiFileTool.Starless);
            var result = new AiFileModelResult(settings);
            foreach (var item in result.Layers) File.WriteAllText(result.PathFor(item), item.ToString());
            cache.Store(key, result, CancellationToken.None);
            using var window = result.Retain();
            result.Dispose();
            Directory.SetLastWriteTimeUtc(Path.Combine(root, key), DateTime.UtcNow.AddDays(-1));
            cache.Store(other, window, CancellationToken.None);
            Assert.False(Directory.Exists(Path.Combine(root, key)));
            Assert.True(Directory.Exists(Path.Combine(root, other)));

            string source = Path.Combine(root, "M31.fits");
            File.WriteAllText(source, "input");
            var document = new AiFileDocument(window, AiFileLayer.Spikes, source, "M31");
            Assert.Equal("M31-diffraction-spikes.fits · Unsaved", document.Title);
            string target = Path.Combine(root, document.Name);
            Assert.Throws<IOException>(() => window.SaveLayer(document.Layer, source, source, CancellationToken.None));
            Assert.Throws<OperationCanceledException>(() => window.SaveLayer(document.Layer, source, target, new CancellationToken(true)));
            Assert.False(File.Exists(target));
            window.SaveLayer(document.Layer, source, target, CancellationToken.None);
            document.SavedPath = target;
            Assert.Equal("M31-diffraction-spikes.fits", document.Title);
            Assert.Equal("Spikes", File.ReadAllText(target));
            Assert.Equal("input", File.ReadAllText(source));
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
