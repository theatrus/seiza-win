using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using Seiza.App.Models;
using Seiza.App.Interop;
using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class MosaicStackingTests
{
    [Fact]
    public void CoverageUsesCoveredPixelsAndMinimumRgbDepth()
    {
        var stats = MosaicCoverage.Analyze(3, 2, 3,
            [0, 1, 1, 1, 1, 1, 3, 2, 2, 3, 4, 3, 4, 4, 4, 12, 12, 12], new float[18]);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4, 4 }, stats.Map);
        Assert.Equal(5.0 / 6, stats.Fill);
        Assert.Equal(0.8, stats.Overlap);
        Assert.Equal(22.0 / 5, stats.MeanDepth);
        Assert.Equal(12u, stats.Peak);
        Assert.Null(stats.MedianSeamStep);
    }

    [Fact]
    public void SeamStepRemovesLinearGradientAndMapReductionPreservesExactCounts()
    {
        const int width = 800, height = 200;
        var counts = new uint[width * height];
        var image = new float[counts.Length];
        for (int i = 0; i < counts.Length; i++)
        {
            int x = i % width;
            counts[i] = x < 400 ? 1u : 2u;
            image[i] = x + (x < 400 ? 0 : 7);
        }
        var stats = MosaicCoverage.Analyze(width, height, 1, counts, image);
        Assert.Equal(7d, stats.MedianSeamStep);
        Assert.Equal(400, stats.Width);
        Assert.Equal(100, stats.Height);
        Assert.Equal(width * height, stats.Covered);
        Assert.Equal(0.5, stats.Overlap);
        Assert.Equal(1, stats.Map[199]);
        Assert.Equal(2, stats.Map[200]);
    }

    private sealed class OrionFactAttribute : FactAttribute
    {
        public OrionFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("SEIZA_TEST_ORION_PANELS") is null)
                Skip = "Set SEIZA_TEST_ORION_PANELS to the twelve Orion Ha master lights.";
        }
    }

    [OrionFact]
    public Task OrionKeepsAllPanelsAndTheFlameBoundarySmooth() => CheckOrionAsync(match: false, correct: false);

    [OrionFact]
    public Task OrionKeepsTheFlameBoundarySmoothWithMatchingOnly() => CheckOrionAsync(match: true, correct: false);

    [OrionFact]
    public Task OrionKeepsTheFlameBoundarySmoothWithGradientCorrection() => CheckOrionAsync(match: true, correct: true);

    private static async Task CheckOrionAsync(bool match, bool correct)
    {
        string source = Environment.GetEnvironmentVariable("SEIZA_TEST_ORION_PANELS")!;
        string[] panels = Directory.GetFiles(source, "*.xisf").OrderDescending(StringComparer.Ordinal).ToArray();
        Assert.Equal(12, panels.Length);
        var routed = await StackInputRouting.RouteAsync(panels);
        Assert.Equal(StackInputKind.Panels, routed.Kind);
        string output = Path.Combine(Path.GetTempPath(), $"orion-{Guid.NewGuid():N}.fits");
        try
        {
            var options = new ImageStackOptions
            {
                CanvasMode = StackCanvasMode.Expanded,
                MaximumCanvasMegasamples = 900,
                MatchMosaicBackgrounds = match,
                CorrectMosaicGradient = correct,
            };
            var request = new ImageStackRequest(routed.Lights, output, options, new ImageStackCalibration())
            {
                PrestackedPanels = true,
            };
            var batch = await ImageStackService.StackBatchAsync(
                [new(new("all", null, routed.Lights), request)], new Progress<ImageStackProgress>());
            var result = Assert.Single(batch.Results);
            Assert.Equal(12, result.AcceptedFrames);
            Assert.Contains("M42-2-2", result.CanvasNote);
            Assert.Empty(result.SnrAnalysis.Points);
            var coverage = Assert.IsType<MosaicCoverage>(result.Coverage);
            Assert.InRange(coverage.Overlap, 0.001, 0.499);
            Assert.InRange(coverage.MeanDepth, 1.001, 1.999);
            Assert.NotNull(coverage.MedianSeamStep);
            Assert.True(coverage.Bins[1] > coverage.Covered / 2);
            Console.WriteLine($"Orion coverage {coverage.Fill:P2}, overlap {coverage.Overlap:P2}, " +
                $"depth {coverage.MeanDepth:F3}, peak {coverage.Peak}, seam {coverage.MedianSeamStep:G4}");
            var strip = ImageSourceService.ReadWindow(output, 6497, 6864, 129, 992);
            // Check geometry before using coordinates on this reference.
            Assert.Equal((17956, 15987), (strip.ImageWidth, strip.ImageHeight));
            double step = FlameStep(strip);
            Console.WriteLine($"Flame boundary step {step:G5}");
            Assert.InRange(step, 0, 0.000025);
        }
        finally { File.Delete(output); }
    }

    // Scan 65 columns around the vertical seam. Compare two eight-pixel
    // medians after removing the local slope measured at the outer edges.
    private static double FlameStep(ImageSourceWindow strip)
    {
        static double Median(IEnumerable<double> samples)
        {
            double[] values = samples.Order().ToArray();
            int middle = values.Length / 2;
            return (values[middle - 1] + values[middle]) / 2;
        }

        var rows = strip.Values.Chunk(strip.Width).Select(row =>
        {
            double left = Median(row.Take(24).Select(v => (double)v));
            double right = Median(row.Skip(105).Select(v => (double)v));
            return row.Select((v, x) => v - x * (right - left) / 105).ToArray();
        }).ToArray();
        return Enumerable.Range(32, 65).Max(x => Math.Abs(Median(rows.Select(row =>
            Median(row[(x + 2)..(x + 10)]) - Median(row[(x - 9)..(x - 1)])))));
    }

    [Fact]
    public void SnrAbiIncludesTheAppendedBinningField()
    {
        Assert.Equal(80, Marshal.SizeOf<NativeSnrSample>());
        Assert.Equal(72, Marshal.OffsetOf<NativeSnrSample>(nameof(NativeSnrSample.BinFactor)).ToInt32());
    }
    [Fact]
    public void CanvasDefaultsAndHostPolicyDoNotChangeNativeOptionsIdentity()
    {
        var fixedOptions = new ImageStackOptions();
        var mosaic = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded };
        Assert.Null(mosaic.MaximumCanvasMegasamples);
        Assert.Equal(0.6, fixedOptions.MinimumOverlap);
        Assert.Equal(0.05, mosaic.MinimumOverlap);
        using JsonDocument json = JsonDocument.Parse(mosaic.ToJson());
        Assert.Equal(0.05, json.RootElement.GetProperty("acceptance").GetProperty("minimum_overlap_fraction").GetDouble());
        Assert.False(json.RootElement.TryGetProperty("canvasMode", out _));
        Assert.False(json.RootElement.TryGetProperty("maximumCanvasMegasamples", out _));
        mosaic.MinimumOverlap = 0.12;
        Assert.Equal(0.12, mosaic.Copy().MinimumOverlap);
        fixedOptions.MinimumOverlap = 0.05;
        Assert.Equal(fixedOptions.ToJson(), new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded }.ToJson());
    }

    [Theory]
    [InlineData(8_000_000_000L, 150)]
    [InlineData(16_000_000_000L, 300)]
    [InlineData(64_000_000_000L, 1024)]
    public void AutomaticCanvasBudgetReservesMemoryAndCapsLargeMachines(long availableBytes, int expected)
    {
        Assert.Equal(expected, ImageStackSession.AutomaticCanvasLimit((ulong)availableBytes));
    }

    [Fact]
    public void InsufficientMemoryCannotPassZeroAndEnableTheNativeDefault()
    {
        Assert.Throws<SeizaCoreException>(() => ImageStackSession.AutomaticCanvasLimit(50_000_000));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1025)]
    public void InvalidCanvasLimitsAreRejected(int limit)
    {
        var options = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, MaximumCanvasMegasamples = limit };
        Assert.NotNull(options.ValidationMessage);
        Assert.Throws<ArgumentException>(() => options.ToJson());
    }

    [Fact]
    public void BayerDrizzleCannotBeSilentlyUsedOnAMosaic()
    {
        Assert.NotNull(new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, CfaIntegration = StackCfaIntegration.BayerDrizzle }.ValidationMessage);
        Assert.Throws<SeizaCoreException>(() => new StackingCoreCapabilities(true, true).RequireExpandedCanvas());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(2, false)]
    public void ExpandedCanvasRefusesLocalNormalizationBeforeReadingAnyInputs(int mode, bool supported)
    {
        var options = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, Normalization = (StackNormalizationMode)mode };
        if (supported) Assert.Null(options.ValidationMessage);
        else
        {
            Assert.Contains("Local normalization", options.ValidationMessage);
            Assert.Throws<ArgumentException>(() => { _ = ImageStackSession.OpenExpandedAsync(
                [@"C:\missing-first.fits", @"C:\missing-second.fits"], options, new ImageStackCalibration()); });
        }
        options.CanvasMode = StackCanvasMode.Reference;
        Assert.Null(options.ValidationMessage);
    }

    [Fact]
    public void MosaicPolicyCannotLeakIntoFixedOrLiveOpenPaths()
    {
        var options = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded };
        Assert.Throws<ArgumentException>(() => { _ = ImageStackSession.OpenAsync(@"C:\anchor.fits", options, new ImageStackCalibration()); });
        Assert.Throws<ArgumentException>(() => { _ = ImageStackSession.OpenWithReferenceImageAsync(@"C:\grid.fits", [@"C:\light.fits"], options, new ImageStackCalibration()); });
        Assert.Throws<ArgumentException>(() => new LiveStackRunConfiguration
        {
            WatchFolder = @"C:\lights", SessionRootDirectory = @"C:\sessions", Options = options,
        }.Validate());
        var request = new ImageStackRequest([@"C:\first.fits", @"C:\second.fits"], @"C:\out.fits", options,
            new ImageStackCalibration()) { AlignmentReferencePath = @"C:\grid.fits" };
        Assert.Throws<ArgumentException>(() => ImageStackValidation.ValidateBatch([new(new("all", null, request.Inputs), request)]));
    }

    [Fact]
    public async Task MosaicOrdersBeforeLearningAndKeepsTheOriginalSelection()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] inputs = ["z.fits", "b.fits", "a.fits", "c.fits"];
            string?[] dates = ["2026-12-12T01:00:00", "2026-12-13T01:00:00", "2026-12-13T01:00:00", null];
            for (int i = 0; i < inputs.Length; i++)
            {
                inputs[i] = Path.Combine(directory, inputs[i]);
                StackingOptionsNativeTests.WriteStarField(inputs[i], i * 8, bayer: false, captureTime: dates[i]);
            }
            string[] expected = [inputs[2], inputs[1], inputs[0], inputs[3]];
            Assert.Equal(expected, ImageStackService.OrderMosaicInputs(inputs, CancellationToken.None));
            Assert.Equal(expected, ImageStackService.OrderMosaicInputs(expected, CancellationToken.None));
            var request = new ImageStackRequest(inputs, Path.Combine(directory, "result.fits"),
                new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, LearnDefects = true },
                new ImageStackCalibration());
            var batch = await ImageStackService.StackBatchAsync([new(new("all", null, inputs), request)], null);
            var result = Assert.Single(batch.Results);
            Assert.Contains("Scored 4 candidate exposures", result.CanvasNote);
            Assert.Contains("sensor defects from 4 lights", result.CanvasNote);
            Assert.Null(request.Options.LearnedDefects);
            Assert.Equal("z.fits", Path.GetFileName(request.Inputs[0]));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void HighRejectionShowsMostFrequentFailureOnlyAtThreshold()
    {
        ImageStackDisposition[] frames = [new("a", true, null), new("b", false, "low overlap"),
            new("c", false, "few stars"), new("d", false, "few stars"), new("e", false, null)];
        var result = new ImageStackResult("out", 1, 4, frames, StackSnrAnalyzer.Analyze([]), null);
        Assert.Contains("few stars", result.RejectionWarning);
        Assert.Null((result with { AcceptedFrames = 2 }).RejectionWarning);
    }

    [Fact]
    public void SampleSpansLongSessionsAndBreaksTiesNearTheMiddle()
    {
        string[] inputs = Enumerable.Range(0, 307).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        string[] sample = ImageStackService.MosaicReferenceSample(inputs);
        Assert.Equal(17, sample.Distinct().Count());
        Assert.Equal("153", sample[0]);
        Assert.Contains("0", sample);
        Assert.Contains("306", sample);
    }

    [Fact]
    public async Task DefaultMosaicAvoidsObstructedNewestLight()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] inputs = ["late.fits", "middle.fits", "early.fits"];
            for (int i = 0; i < inputs.Length; i++)
            {
                inputs[i] = Path.Combine(directory, inputs[i]);
                StackingOptionsNativeTests.WriteStarField(inputs[i], i, bayer: true, side: 512,
                    captureTime: $"2026-12-12T0{3 - i}:00:00", obstructed: i == 0);
            }
            var request = new ImageStackRequest(inputs, Path.Combine(directory, "out.fits"),
                new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, LearnDefects = false },
                new ImageStackCalibration());
            var batch = await ImageStackService.StackBatchAsync([new(new("all", null, inputs), request)], null);
            var result = Assert.Single(batch.Results);
            Assert.Contains("Scored 3 candidate exposures", result.CanvasNote);
            Assert.DoesNotContain("Using late.fits", result.CanvasNote);
            Assert.Equal(3, result.Dispositions.Count);
            Assert.True(result.AcceptedFrames >= 2);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PublishedBatchMosaicCountsItsAnchorOnceAndCarriesPlanningNotes()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Seiza.App.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string first = Path.Combine(directory, "anchor.fits"), second = Path.Combine(directory, "offset.fits");
            StackingOptionsNativeTests.WriteStarField(first, 0, bayer: false);
            StackingOptionsNativeTests.WriteStarField(second, 20, bayer: false);
            string[] inputs = [first, second];
            var request = new ImageStackRequest(inputs, Path.Combine(directory, "out.fits"),
                new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, LearnDefects = true },
                new ImageStackCalibration()) { MosaicReferencePath = second };
            ImageStackBatchResult batch = await ImageStackService.StackBatchAsync([new(new("all", null, inputs), request)], progress: null);
            ImageStackResult result = Assert.Single(batch.Results);
            Assert.Equal(2, result.AcceptedFrames);
            Assert.Equal(0, result.RejectedFrames);
            Assert.Equal(2, result.Dispositions.Count);
            Assert.Contains("Defect learning off", result.CanvasNote);
            Assert.Contains($"Using {Path.GetFileName(second)} as the mosaic reference", result.CanvasNote);
            Assert.Contains("Expanded mosaic canvas", result.CanvasNote);
            Assert.Empty(result.SnrAnalysis.Points);
            Assert.Null(result.SnrWarning);
            var coverage = Assert.IsType<MosaicCoverage>(result.Coverage);
            Assert.Equal(2u, coverage.Peak);
            Assert.InRange(coverage.MeanDepth, 1.001, 1.999);
            Assert.True(result.Dispositions[1].Diagnostics?.RmsPixels >= 0);
            Assert.True(File.Exists(result.OutputPath));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void LensGridRetainsMissingCellsAndSupportsOlderCores()
    {
        using var older = JsonDocument.Parse("{}");
        Assert.Null(MosaicResidualCell.ReadGrid(older.RootElement));
        using var shortGrid = JsonDocument.Parse("""{"sensorRegions":[null]}""");
        Assert.Null(MosaicResidualCell.ReadGrid(shortGrid.RootElement));
        using var lens = JsonDocument.Parse("""
            {"sensorRegions":[null,null,null,null,null,{"panels":3,"pairs":65,"rmsPixels":0.45},null,null,null]}
            """);
        var grid = MosaicResidualCell.ReadGrid(lens.RootElement);
        Assert.NotNull(grid);
        Assert.Null(grid[4]);
        Assert.Equal(new MosaicResidualCell(0.45, 3, 65), grid[5]);
    }

    [Fact]
    public void MatchingRequiresAnExpandedNormalizedReplay()
    {
        var options = new ImageStackOptions();
        Assert.DoesNotContain("matchMosaicBackgrounds", options.ToJson());
        options.MatchMosaicBackgrounds = true;
        Assert.NotNull(options.ValidationMessage);
        options.CanvasMode = StackCanvasMode.Expanded;
        using var json = JsonDocument.Parse(options.ToJson());
        Assert.True(json.RootElement.GetProperty("matchMosaicBackgrounds").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("correctMosaicGradient", out _));
        options.CorrectMosaicGradient = true;
        using var corrected = JsonDocument.Parse(options.ToJson());
        Assert.True(corrected.RootElement.GetProperty("correctMosaicGradient").GetBoolean());
        options.MatchMosaicBackgrounds = false;
        Assert.Throws<ArgumentException>(() => options.ToJson());
        options.MatchMosaicBackgrounds = true;
        options.RemoveTransients = false;
        Assert.NotNull(options.ValidationMessage);
        options.RemoveTransients = true;
        options.Normalization = StackNormalizationMode.None;
        Assert.NotNull(options.ValidationMessage);
        options.Normalization = StackNormalizationMode.LocalBackground;
        Assert.Null(options.ValidationMessage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinalMosaicConsumesTheHandleEvenOnReplayFailure(bool retain)
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] paths = [Path.Combine(directory, "a.fits"), Path.Combine(directory, "b.fits")];
            StackingOptionsNativeTests.WriteStarField(paths[0], 0, bayer: false);
            StackingOptionsNativeTests.WriteStarField(paths[1], 20, bayer: false);
            var options = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, MatchMosaicBackgrounds = true, CorrectMosaicGradient = retain };
            await using var session = await ImageStackSession.OpenExpandedAsync(paths, options, new ImageStackCalibration());
            if (retain) await session.RetainMosaicFramesAsync(directory, CancellationToken.None);
            foreach (string path in paths) await session.PushFrameAsync(path);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => session.FinishMosaicAsync(0, 0, null, directory, canceled.Token));
            Assert.Equal(2, (await session.GetCountsAsync()).AcceptedFrames);
            if (!retain)
            {
                await Assert.ThrowsAsync<SeizaCoreException>(() =>
                    session.FinishMosaicAsync(0, 0, null, Path.Combine(directory, "missing"), CancellationToken.None));
                await Assert.ThrowsAsync<InvalidOperationException>(() => session.FinishAsync());
                return;
            }
            await using var snapshot = await session.FinishMosaicAsync(0, 0, null, directory, CancellationToken.None);
            Assert.Equal(2, snapshot.AcceptedFrames);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.FinishAsync());
            Assert.Empty(Directory.EnumerateDirectories(directory));
            await Assert.ThrowsAsync<SeizaCoreException>(() => snapshot.WriteFitsAsync(paths[0], paths));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PublishedCanvasMemoryCeilingIsEnforced()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Seiza.App.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string first = Path.Combine(directory, "anchor.fits"), second = Path.Combine(directory, "offset.fits");
            StackingOptionsNativeTests.WriteStarField(first, 0, bayer: false, side: 1024);
            StackingOptionsNativeTests.WriteStarField(second, 20, bayer: false, side: 1024);
            var options = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, MaximumCanvasMegasamples = 1 };
            var error = await Assert.ThrowsAsync<SeizaCoreException>(() => ImageStackSession.OpenExpandedAsync([first, second], options, new ImageStackCalibration()));
            Assert.Contains("sample", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PublishedMosaicPlansAnEmptyCanvasThenPushesEveryLightAndReintegrates()
    {
        Assert.True(StackingCoreCapabilities.Current.SupportsExpandedCanvas);
        string directory = Path.Combine(Path.GetTempPath(), "Seiza.App.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string first = Path.Combine(directory, "anchor.fits"), second = Path.Combine(directory, "offset.fits");
            StackingOptionsNativeTests.WriteStarField(first, 0, bayer: false);
            StackingOptionsNativeTests.WriteStarField(second, 20, bayer: false);
            byte[] original = SHA256.HashData(File.ReadAllBytes(first));
            var options = new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded, MaximumCanvasMegasamples = 1 };
            await using var session = await ImageStackSession.OpenExpandedAsync([first, second], options, new ImageStackCalibration());
            var state = await session.GetStateAsync();
            Assert.Equal(0, state.AcceptedFrames);
            Assert.True(state.Width > 256 || state.Height > 256);
            Assert.Contains("Expanded mosaic canvas", session.CanvasNote);
            Assert.True((await session.PushFrameAsync(first)).Disposition.Accepted);
            Assert.True((await session.PushFrameAsync(second)).Disposition.Accepted);
            Assert.Equal(2, (await session.GetCountsAsync()).AcceptedFrames);
            using ImageStackSnapshot snapshot = await session.ReintegrateAsync(0, 0, progress: null);
            Assert.Equal(2, snapshot.AcceptedFrames);
            string output = Path.Combine(directory, "mosaic.fits");
            await snapshot.WriteFitsAsync(output, [first, second]);
            Assert.True(File.Exists(output));
            await Assert.ThrowsAsync<SeizaCoreException>(() => snapshot.WriteFitsAsync(first, [first, second]));
            Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(first)));
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageStackSession.OpenExpandedAsync([first, second], options, new ImageStackCalibration(), canceled.Token));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PublishedFixedStackPreviewRemainsRenderable()
    {
        string directory = Path.Combine(Path.GetTempPath(), "Seiza.App.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "anchor.fits");
            StackingOptionsNativeTests.WriteStarField(path, 0, bayer: false);
            await using var session = await ImageStackSession.OpenAsync(path, new ImageStackOptions(), new ImageStackCalibration());
            RenderedImageData preview = await session.RenderPreviewAsync(LiveStackRunConfiguration.DefaultPreviewProcessingJson, 128);
            Assert.True(preview.Width <= 128 && preview.Height <= 128);
            Assert.NotEmpty(preview.Bgra);

            string second = Path.Combine(directory, "second.fits");
            StackingOptionsNativeTests.WriteStarField(second, 2, bayer: false);
            string[] inputs = [path, second];
            var request = new ImageStackRequest(inputs, Path.Combine(directory, "fixed.fits"),
                new ImageStackOptions(), new ImageStackCalibration());
            var batch = await ImageStackService.StackBatchAsync([new(new("all", null, inputs), request)], null);
            var result = Assert.Single(batch.Results);
            Assert.Null(result.Coverage);
            Assert.Equal(2, result.SnrAnalysis.Points.Count);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
