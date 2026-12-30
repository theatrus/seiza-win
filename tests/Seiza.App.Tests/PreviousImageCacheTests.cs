using System.Text.Json;
using Seiza.App.Models;
using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class PreviousImageCacheTests
{
    private static ImageSourceHeader Header() => new(new Dictionary<string, JsonElement>(), [], []);
    private static RenderedImageData Frame(byte value) => new([value, value, value, 255], 1, 1,
        new(1, 1, 1, "FITS", "mono", null, new(0, 1, .5, .5, .1), new Dictionary<string, JsonElement>()));

    [Theory]
    [InlineData(4096, 2048, 50, 64)]
    [InlineData(8192, 4096, 50, 128)]
    [InlineData(16384, 8192, 50, 256)]
    [InlineData(32768, 16384, 50, 256)]
    [InlineData(8192, 1536, 81, 96)]
    [InlineData(4096, 900, 78, 0)]
    [InlineData(16384, 2000, 88, 0)]
    [InlineData(8192, 1228, 85, 0)]
    public void BudgetUsesBothCapacityAndCurrentPressure(long total, long free, int load, long expected)
    {
        const long mib = 1024 * 1024;
        Assert.Equal(expected * mib, PreviousImageCache.Budget(total * mib, free * mib, (uint)load));
    }

    [Fact]
    public void FourDocumentsShareOneLimitAndEvictOldestFirst()
    {
        var pool = new PreviousImageCache.History();
        var caches = Enumerable.Range(0, 4).Select(_ => new PreviousImageCache(pool)).ToArray();
        var headers = caches.Select(_ => Header()).ToArray();
        var recipe = FitsImageProcessingConfiguration.Default.Clone();
        for (int i = 0; i < caches.Length; i++)
        {
            caches[i].Commit(headers[i], recipe, Frame((byte)i), null);
            caches[i].Commit(Header(), recipe, Frame(50), 8);
        }
        Assert.Null(caches[0].Take(headers[0], recipe));
        Assert.Null(caches[1].Take(headers[1], recipe));
        Assert.Equal((byte)2, caches[2].Take(headers[2], recipe)!.Bgra[0]);
        Assert.Equal((byte)3, caches[3].Take(headers[3], recipe)!.Bgra[0]);
    }

    [Fact]
    public void PressureTrimsIdleDocumentsAndRecoveryAllowsNewHistory()
    {
        var pool = new PreviousImageCache.History();
        var a = new PreviousImageCache(pool);
        var b = new PreviousImageCache(pool);
        var recipe = FitsImageProcessingConfiguration.Default.Clone();
        var first = Header();
        var second = Header();
        foreach (var cache in new[] { a, b })
        {
            cache.Commit(first, recipe, Frame(1), null);
            cache.Commit(second, recipe, Frame(2), 8);
        }
        pool.Trim(4);
        Assert.Null(a.Take(first, recipe));
        pool.Trim(0);
        Assert.Null(b.Take(first, recipe));
        b.Commit(first, recipe, Frame(3), 4);
        a.Clear();
        Assert.Equal((byte)2, b.Take(second, recipe)!.Bgra[0]);
    }

    [Fact]
    public void AlternatingUsesOriginalBuffersAndThirdFrameEvicts()
    {
        var cache = new PreviousImageCache();
        var recipe = FitsImageProcessingConfiguration.Default.Clone();
        var a = Header();
        var b = Header();
        var first = Frame(1);
        var second = Frame(2);
        cache.Commit(a, recipe, first, 0);
        cache.Commit(b, recipe, second, 4);
        Assert.Same(first, cache.Take(a, recipe.Clone()));
        cache.Commit(a, recipe, first, 4);
        Assert.Same(second, cache.Take(b, recipe));
        cache.Commit(b, recipe, second, 4);
        Assert.Null(cache.Take(Header(), recipe));
        Assert.Null(cache.Take(a, recipe));
    }

    [Fact]
    public void EqualHeaderWithNewIdentityAndEditedRecipeBothMiss()
    {
        var cache = new PreviousImageCache();
        var recipe = FitsImageProcessingConfiguration.Default.Clone();
        var a = Header();
        cache.Commit(a, recipe, Frame(1), 0);
        cache.Commit(Header(), recipe, Frame(2), 4);
        Assert.Null(cache.Take(a with { }, recipe));
        cache.Commit(a, recipe, Frame(1), 0);
        cache.Commit(Header(), recipe, Frame(2), 4);
        recipe.StretchStack.Stages[0].TargetMedian += .01;
        Assert.Null(cache.Take(a, recipe));
    }

    [Fact]
    public void BudgetMissingHeadersAiAndInteractivePreviewsBlockReuse()
    {
        var cache = new PreviousImageCache();
        var a = Header();
        var recipe = FitsImageProcessingConfiguration.Default.Clone();
        void ExpectMiss(ImageSourceHeader? header, FitsImageProcessingConfiguration settings, long budget)
        {
            cache.Commit(header, settings, Frame(1), 0);
            cache.Commit(Header(), recipe, Frame(2), budget);
            Assert.Null(cache.Take(header, settings));
        }
        ExpectMiss(a, recipe, 3);
        ExpectMiss(null, recipe, 4);
        ExpectMiss(a, recipe.Clone(interactivePreview: true), 4);
        ExpectMiss(a, new(recipe.StretchStack, null, ai: new(new AiProcessing())), 4);
        cache.Commit(a, recipe, Frame(1), 0);
        cache.Commit(Header(), recipe, Frame(2), 4);
        cache.Clear();
        Assert.Null(cache.Take(a, recipe));
    }
}
