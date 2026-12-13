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
        ExpectMiss(a, new(recipe.StretchStack, null, ai: new AiProcessing()), 4);
        cache.Commit(a, recipe, Frame(1), 0);
        cache.Commit(Header(), recipe, Frame(2), 4);
        cache.Clear();
        Assert.Null(cache.Take(a, recipe));
    }
}
