using System.Diagnostics;
using System.Security.Cryptography;
using Seiza.App.Models;
using Seiza.App.Services;
using Xunit;
using Xunit.Abstractions;

namespace Seiza.App.Tests;

public sealed class PreviewLatencyTests(ITestOutputHelper output)
{
    // Opt-in diagnostic. The timer stops at managed pixels, before Win2D upload.
    [Fact]
    public async Task MeasureStretchPreview()
    {
        string? path = Environment.GetEnvironmentVariable("SEIZA_PREVIEW_BENCHMARK");
        if (string.IsNullOrEmpty(path)) return;

        var settings = FitsImageProcessingConfiguration.Default.Clone(interactivePreview: true);
        var scheduler = new StretchPreviewScheduler();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i <= 30; i++)
        {
            settings.StretchStack.Stages[0].TargetMedian = 0.2 + i * 0.001;
            RenderedImageData? image = null;
            double wait = 0;
            var clock = Stopwatch.StartNew();
            async Task Render(CancellationToken token)
            {
                wait = clock.Elapsed.TotalMilliseconds;
                image = await ImageRenderService.RenderAsync(path, settings, 2048, cancellationToken: token);
            }
            await scheduler.ScheduleAsync(expensive: false, Render);
            clock.Stop();
            Assert.NotNull(image);
            digest.AppendData(image.Bgra);
            output.WriteLine($"{i} wait={wait:F2} total={clock.Elapsed.TotalMilliseconds:F2}");
        }
        output.WriteLine(Convert.ToHexString(digest.GetHashAndReset()));
    }
}
