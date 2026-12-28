using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Seiza.App.Interop;
using Seiza.App.Models;
using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class SharedMosaicCanvasTests
{
    private const int Side = 256;
    internal const int Sky = 1;
    private const int OtherSky = 2;
    // Where exposures start along the sky strip: two panels, and one between them.
    private static readonly int[] TwoPanels = [0, 2, 150, 152];
    private static readonly int[] Between = [70, 72, 74];
    private static readonly int[] ThreePanels = [0, 2, 150, 152, 300, 302];
    private static readonly int[] LargePanels = [0, 6, 500];

    [Fact]
    public void PlannerShortfallIsReadFromTheCoreNoteAndJudgedByShare()
    {
        MosaicShortfall most = MosaicShortfall.Read(
            ["252 of 442 lights did not join the canvas, which holds 1 panel, and are rejected when pushed"], 442);
        Assert.Equal(new MosaicShortfall(252, 442), most);
        Assert.True(most.Excessive);

        // The union's own total wins over the caller's count.
        MosaicShortfall few = MosaicShortfall.Read(
        [
            "lens correction changes the pixel grid; original WCS is omitted.",
            "2 of 30 lights did not join the canvas, which holds 3 panels, and are rejected when pushed; " +
                "they matched a panel but overlapped the canvas by at most 0.031, below the minimum overlap of 0.05",
            "6 channel lights could not register or normalize on the shared canvas and will be rejected when pushed",
        ], 12);
        Assert.Equal(new MosaicShortfall(2, 30), few);
        Assert.False(few.Excessive);

        Assert.Equal(new MosaicShortfall(0, 9), MosaicShortfall.Read([], 9));
        Assert.Equal(new MosaicShortfall(0, 9), MosaicShortfall.Read(["9 of 4 lights did not join the canvas"], 9));
        Assert.Equal(new MosaicShortfall(0, 9), MosaicShortfall.Read(["some of 4 lights did not join the canvas"], 9));
        Assert.False(new MosaicShortfall(1, 10).Excessive);
        // One or two strays are not the anchor's fault, unless that is most of a tiny set.
        Assert.False(new MosaicShortfall(2, 19).Excessive);
        Assert.False(new MosaicShortfall(1, 5).Excessive);
        Assert.True(new MosaicShortfall(3, 29).Excessive);
        Assert.False(new MosaicShortfall(3, 30).Excessive);
        Assert.True(new MosaicShortfall(2, 4).Excessive);

        Assert.True(new MosaicShortfall(0, 12).ClearlyBetterThan(new MosaicShortfall(6, 12)));
        Assert.True(new MosaicShortfall(4, 30).ClearlyBetterThan(new MosaicShortfall(7, 30)));
        Assert.False(new MosaicShortfall(4, 32).ClearlyBetterThan(new MosaicShortfall(5, 32)));
        Assert.False(new MosaicShortfall(6, 12).ClearlyBetterThan(new MosaicShortfall(0, 12)));
        Assert.False(new MosaicShortfall(0, 0).Excessive);
    }

    [Fact]
    public void ProbeSamplesSpanTheCaptureOrderAndCandidatesStartWithTheDefault()
    {
        string[] lights = Enumerable.Range(0, 100).Select(index => $"light-{index:D3}.fits").ToArray();
        string[] sample = ImageStackService.SampleLights(lights, 32);
        Assert.Equal(32, sample.Length);
        Assert.Equal(sample.Length, sample.Distinct().Count());
        Assert.Equal(lights[0], sample[0]);
        Assert.Equal(lights[^1], sample[^1]);
        Assert.Equal(sample.Order(StringComparer.Ordinal), sample);
        Assert.Equal(lights[..5], ImageStackService.SampleLights(lights[..5], 32));

        Assert.Equal(["light-000.fits", "light-050.fits", "light-025.fits", "light-075.fits"],
            ImageStackService.AnchorCandidates(lights));
        Assert.Equal(["light-000.fits", "light-001.fits"], ImageStackService.AnchorCandidates(lights[..2]));
        Assert.Equal(["light-000.fits", "light-001.fits", "light-002.fits"], ImageStackService.AnchorCandidates(lights[..3]));
    }

    [Fact]
    public void LargeLossesAreSaidPlainlyWithTheirMostCommonReason()
    {
        ImageStackDisposition[] dispositions =
        [
            new("a.fits", true, null),
            new("b.fits", false, "registration failed: no panel matched"),
            new("c.fits", false, "registration failed: no panel matched"),
            new("d.fits", false, "too few stars"),
        ];
        string warning = Assert.IsType<string>(
            ImageStackService.MosaicRejectionWarning(dispositions, 3, 4, pinnedReference: false));
        Assert.StartsWith("3 of 4 lights were not stacked.", warning);
        Assert.Contains("(2 lights): registration failed: no panel matched.", warning);
        Assert.DoesNotContain("chosen mosaic reference", warning);
        Assert.Contains("chosen mosaic reference",
            ImageStackService.MosaicRejectionWarning(dispositions, 3, 4, pinnedReference: true));
        Assert.Null(ImageStackService.MosaicRejectionWarning(dispositions, 1, 10, pinnedReference: true));
    }

    [Fact]
    public void SharedCanvasChannelsUseTheCoreFieldNamesAndOmitAbsentMasters()
    {
        string json = MosaicCanvasChannel.ToJson(
        [
            (["C:\\a.fits", "C:\\b.fits"], null, null, null, 0),
            (["C:\\c.fits"], "C:\\bias.fits", "C:\\dark.fits", "C:\\flat.fits", 300),
        ]);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement first = document.RootElement[0], second = document.RootElement[1];
        Assert.Equal(["paths"], first.EnumerateObject().Select(property => property.Name));
        Assert.Equal(2, first.GetProperty("paths").GetArrayLength());
        Assert.Equal(["paths", "bias", "dark", "flat", "darkExposureSeconds"],
            second.EnumerateObject().Select(property => property.Name));
        Assert.Equal(300, second.GetProperty("darkExposureSeconds").GetDouble());
    }

    [Fact]
    public void SharedCanvasIsAnExpandedPolicyAndAProbedCapability()
    {
        Assert.True(StackingCoreCapabilities.Current.SupportsSharedMosaicCanvas);
        Assert.Throws<SeizaCoreException>(() => new StackingCoreCapabilities(true, true, true).RequireSharedMosaicCanvas());

        string[] inputs = [@"C:\first.fits", @"C:\second.fits"];
        var fixedGrid = new ImageStackRequest(inputs, @"C:\out.fits", new ImageStackOptions(), new ImageStackCalibration())
        {
            SharedCanvasKey = string.Empty,
        };
        Assert.Throws<ArgumentException>(() => ImageStackValidation.ValidateBatch([new(new("all", null, inputs), fixedGrid)]));
        var pinnedNothing = new ImageStackRequest(inputs, @"C:\out.fits",
            new ImageStackOptions { CanvasMode = StackCanvasMode.Expanded }, new ImageStackCalibration())
        {
            MosaicReferencePinned = true,
        };
        Assert.Throws<ArgumentException>(() => ImageStackValidation.ValidateBatch([new(new("all", null, inputs), pinnedNothing)]));

        // The next filter is placed while the previous stack is still open.
        Assert.Equal(200, ImageStackSession.AutomaticCanvasLimit(16_000_000_000, sharedCanvas: true));
        Assert.Equal(300, ImageStackSession.AutomaticCanvasLimit(16_000_000_000));
        Assert.Equal(1024, ImageStackSession.AutomaticCanvasLimit(128_000_000_000, sharedCanvas: true));
    }

    [Fact]
    public async Task ThePlannerCountsALightThatJoinsNoPanelInWordsTheGuardReads()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] lights =
            [
                WriteSky(directory, "a.fits", Sky, 0, 1),
                WriteSky(directory, "b.fits", Sky, 3, 2),
                WriteSky(directory, "elsewhere.fits", OtherSky, 0, 3),
            ];
            await using ImageStackSession session = await ImageStackSession.OpenExpandedAsync(
                lights, Expanded(), new ImageStackCalibration());
            // A change to this sentence in the core must fail here, not
            // quietly turn the anchor check off.
            Assert.Equal(new MosaicShortfall(1, 3), MosaicShortfall.Read(session.PlanningNotes, lights.Length));
            Assert.True(session.CanvasWidth >= Side && session.CanvasHeight >= Side);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task FiltersOfOneMosaicShareOneGridOnlyWhenAsked()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The first filter covers two panels, the second one pointing between them.
            string[] wide = [.. TwoPanels.Select((left, index) => WriteSky(directory, $"wide-{index}.fits", Sky, left, index))];
            string[] middle = [.. Between.Select((left, index) => WriteSky(directory, $"middle-{index}.fits", Sky, left, 10 + index))];

            ImageStackBatchResult separate = await StackAsync(directory, "separate", null, wide, middle);
            (int Width, int Height) wideAlone = Dimensions(separate.Results[0].OutputPath);
            (int Width, int Height) middleAlone = Dimensions(separate.Results[1].OutputPath);
            Assert.True(wideAlone.Width > middleAlone.Width + 100, $"{wideAlone} and {middleAlone}");
            Assert.All(separate.Results, result => Assert.DoesNotContain("One canvas shared", result.CanvasNote));

            var reports = new List<string>();
            ImageStackBatchResult shared = await StackAsync(directory, "shared", string.Empty, [wide, middle], reports);
            Assert.Equal(["shared-0.fits", "shared-1.fits"], shared.Results.Select(result => Path.GetFileName(result.OutputPath)));
            Assert.Equal((4, 0), (shared.Results[0].AcceptedFrames, shared.Results[0].RejectedFrames));
            Assert.Equal((3, 0), (shared.Results[1].AcceptedFrames, shared.Results[1].RejectedFrames));
            (int Width, int Height) grid = Dimensions(shared.Results[0].OutputPath);
            Assert.Equal(grid, Dimensions(shared.Results[1].OutputPath));
            Assert.True(grid.Width >= wideAlone.Width - 2, $"{grid} and {wideAlone}");
            Assert.All(shared.Results, result =>
            {
                Assert.Contains("One canvas shared by Wide, Middle", result.CanvasNote);
                Assert.Contains("Expanded mosaic canvas", result.CanvasNote);
                Assert.Null(result.MosaicWarning);
                Assert.IsType<MosaicCoverage>(result.Coverage);
            });
            Assert.Contains(reports, message => message.Contains("Placing Middle on the shared canvas", StringComparison.Ordinal));

            // The same star lands on the same pixel of both outputs.
            Assert.Equal(BrightestPixel(shared.Results[0].OutputPath, 100, 200), BrightestPixel(shared.Results[1].OutputPath, 100, 200));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>
    /// The core keeps a stack's accumulator on the GPU only for frames of a
    /// megasample or more, and could not place another filter while one was
    /// there. Without a GPU this runs on the CPU and proves only the rest.
    /// </summary>
    [Fact]
    public async Task LargeLightsShareACanvasWithTheGpuOn()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            const int side = 1100;
            string[] Filter(string name, int minute) => [.. LargePanels.Select((left, index) =>
                WriteSky(directory, $"{name}-{index}.fits", Sky, left, minute + index, strip: 1700, side: side))];
            ImageStackOptions options = Expanded();
            options.UseGpu = true;
            ImageStackBatchResult batch = await ImageStackService.StackBatchAsync(
                Jobs(directory, "gpu", string.Empty, options, Filter("first", 0), Filter("second", 10), Filter("third", 20)), null);
            Assert.Equal([3, 3, 3], batch.Results.Select(result => result.AcceptedFrames));
            Assert.Single(batch.Results.Select(result => Dimensions(result.OutputPath)).Distinct());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ASharedCanvasMatchesPanelBackgroundsWithoutTheUnionPlansStaleNote()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] wide = [.. TwoPanels.Select((left, index) => WriteSky(directory, $"wide-{index}.fits", Sky, left, index))];
            string[] middle = [.. Between.Select((left, index) => WriteSky(directory, $"middle-{index}.fits", Sky, left, 10 + index))];

            // The union is planned without normalization, so the core says
            // matching is off. That is true only when the filter's own is.
            ImageStackBatchResult plain = await StackAsync(directory, "plain", string.Empty, wide, middle);
            Assert.All(plain.Results, result => Assert.Contains("Panel background matching is off", result.CanvasNote));

            ImageStackBatchResult matched = await StackAsync(directory, "matched", string.Empty, [wide, middle], null, matchBackgrounds: true);
            Assert.Equal((4, 3), (matched.Results[0].AcceptedFrames, matched.Results[1].AcceptedFrames));
            Assert.Equal(Dimensions(matched.Results[0].OutputPath), Dimensions(matched.Results[1].OutputPath));
            Assert.All(matched.Results, result =>
            {
                Assert.Contains("Final integration ran with overlap matching enabled", result.CanvasNote);
                Assert.DoesNotContain("Panel background matching is off", result.CanvasNote);
            });
            // The registered-frame cache beside the outputs is gone.
            Assert.Empty(Directory.EnumerateDirectories(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AnAnchorThatConnectsNothingIsReplacedUnlessItWasPicked()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The newest light, the default anchor, looks at another part of the sky.
            string[] lights =
            [
                .. Enumerable.Range(0, 5).Select(index => WriteSky(directory, $"light-{index}.fits", Sky, index * 3, index)),
                WriteSky(directory, "elsewhere.fits", OtherSky, 0, 9),
            ];
            ImageStackBatchResult batch = await StackAsync(directory, "guarded", null, lights);
            ImageStackResult result = Assert.Single(batch.Results);
            Assert.Equal((5, 1), (result.AcceptedFrames, result.RejectedFrames));
            Assert.Contains("mosaic on elsewhere.fits connected no other light", result.MosaicWarning);
            Assert.Contains("so the canvas is anchored on light-", result.MosaicWarning);
            Assert.Contains("as the mosaic reference", result.CanvasNote);
            Assert.DoesNotContain("Newest first", result.CanvasNote);
            Assert.False(result.Dispositions.Single(item => item.Source!.EndsWith("elsewhere.fits", StringComparison.Ordinal)).Accepted);

            string output = Path.Combine(directory, "pinned.fits");
            var pinned = new ImageStackRequest(lights, output, Expanded(), new ImageStackCalibration())
            {
                MosaicReferencePath = lights[^1],
                MosaicReferencePinned = true,
            };
            await Assert.ThrowsAsync<SeizaCoreException>(() =>
                ImageStackService.StackBatchAsync([new(new("all", null, lights), pinned)], null));
            Assert.False(File.Exists(output));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ALargeMosaicJudgesItsAnchorOnASampleBeforePlanningInFull()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            int count = ImageStackService.MosaicProbeThreshold + 2;
            string[] lights =
            [
                .. Enumerable.Range(0, count - 1).Select(index => WriteSky(directory, $"light-{index:D2}.fits", Sky, index % 6 * 2, index)),
                WriteSky(directory, "elsewhere.fits", OtherSky, 0, 99),
            ];
            var reports = new List<string>();
            ImageStackBatchResult batch = await StackAsync(directory, "sampled", null, [lights], reports, removeTransients: false);
            ImageStackResult result = Assert.Single(batch.Results);
            Assert.Equal((count - 1, 1), (result.AcceptedFrames, result.RejectedFrames));
            Assert.Contains("mosaic on elsewhere.fits connected no other light", result.MosaicWarning);
            Assert.Contains(reports, message => message.Contains("Checking mosaic anchor 1 of 4 on a sample of lights", StringComparison.Ordinal));
            Assert.Contains(reports, message => message.Contains("Checking mosaic anchor 2 of 4 on a sample of lights", StringComparison.Ordinal));
            Assert.DoesNotContain(reports, message => message.Contains("Checking mosaic anchor 3 of 4", StringComparison.Ordinal));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ASharedCanvasIsAnchoredByAFilterThatConnectsItAndKeepsTheBatchOrder()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The first filter's newest light cannot anchor the geometry, nor
            // later its own brightness, so both are taken from other lights.
            string[] first =
            [
                .. TwoPanels.Select((left, index) => WriteSky(directory, $"first-{index}.fits", Sky, left, index)),
                WriteSky(directory, "elsewhere.fits", OtherSky, 0, 30),
            ];
            string[] second = [.. Between.Select((left, index) => WriteSky(directory, $"second-{index}.fits", Sky, left, 10 + index))];
            ImageStackBatchResult batch = await StackAsync(directory, "anchored", string.Empty, first, second);
            Assert.Equal(["anchored-0.fits", "anchored-1.fits"], batch.Results.Select(result => Path.GetFileName(result.OutputPath)));
            Assert.Equal((4, 1), (batch.Results[0].AcceptedFrames, batch.Results[0].RejectedFrames));
            Assert.Equal((3, 0), (batch.Results[1].AcceptedFrames, batch.Results[1].RejectedFrames));
            Assert.Equal(Dimensions(batch.Results[0].OutputPath), Dimensions(batch.Results[1].OutputPath));
            // The filter that anchors the canvas says why the default was passed over.
            Assert.Contains("mosaic on elsewhere.fits connected no other light", batch.Results[1].MosaicWarning);
            Assert.Contains("geometry anchored on second-", batch.Results[1].CanvasNote);
            Assert.Contains("elsewhere.fits could not be placed on the shared canvas", batch.Results[0].MosaicWarning);
            Assert.Contains("anchors this filter's brightness instead", batch.Results[0].MosaicWarning);
            Assert.DoesNotContain("Newest first", batch.Results[0].CanvasNote);
            Assert.Contains("Newest first", batch.Results[1].CanvasNote);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ASampleThatMissesTheBridgeDoesNotCondemnTheDefaultAnchor()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // Two panels that only one light connects, and the sample skips it.
            int count = ImageStackService.MosaicProbeThreshold + 2, bridge = count / 2 - 1;
            string[] lights = [.. Enumerable.Range(0, count).Select(order => WriteSky(directory, $"light-{order:D2}.fits", Sky,
                order == bridge ? 130 : (order < bridge ? 0 : 260) + order % 4 * 2, count - 1 - order))];
            Assert.DoesNotContain(lights[bridge], ImageStackService.SampleLights(lights, ImageStackService.MosaicProbeLights));
            Assert.DoesNotContain(lights[bridge], ImageStackService.AnchorCandidates(lights));
            var reports = new List<string>();
            ImageStackBatchResult batch = await StackAsync(directory, "bridge", null, [lights], reports, removeTransients: false);
            ImageStackResult result = Assert.Single(batch.Results);
            Assert.Contains(reports, message => message.Contains("Checking mosaic anchor 4 of 4 on a sample", StringComparison.Ordinal));
            Assert.Equal((count, 0), (result.AcceptedFrames, result.RejectedFrames));
            Assert.Null(result.MosaicWarning);
            Assert.Contains("Newest first, starting with light-00.fits", result.CanvasNote);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AFilterOfAnotherSkyGetsItsOwnCanvasAndTheRestStillShare()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] wide = [.. TwoPanels.Select((left, index) => WriteSky(directory, $"wide-{index}.fits", Sky, left, index))];
            string[] island = [.. Between.Select((left, index) => WriteSky(directory, $"island-{index}.fits", OtherSky, left, 10 + index))];
            string[] third = [.. Between.Select((left, index) => WriteSky(directory, $"third-{index}.fits", Sky, left, 20 + index))];
            ImageStackBatchResult batch = await StackAsync(directory, "mixed", string.Empty, wide, island, third);
            Assert.Equal(["mixed-0.fits", "mixed-1.fits", "mixed-2.fits"], batch.Results.Select(result => Path.GetFileName(result.OutputPath)));
            Assert.Equal([4, 3, 3], batch.Results.Select(result => result.AcceptedFrames));
            Assert.Equal(0, batch.RejectedFrames);
            Assert.Equal(Dimensions(batch.Results[0].OutputPath), Dimensions(batch.Results[2].OutputPath));
            Assert.NotEqual(Dimensions(batch.Results[0].OutputPath), Dimensions(batch.Results[1].OutputPath));
            Assert.Contains("Middle could not be placed on the canvas of the other filters", batch.Results[1].MosaicWarning);
            Assert.Contains("its own pixel grid", batch.Results[1].MosaicWarning);
            Assert.Null(batch.Results[0].MosaicWarning);
            Assert.Null(batch.Results[2].MosaicWarning);
            // Only the outputs that line up say so.
            Assert.Contains("One canvas shared by Wide, Third,", batch.Results[0].CanvasNote);
            Assert.Contains("One canvas shared by Wide, Third,", batch.Results[2].CanvasNote);
            Assert.DoesNotContain("One canvas shared", batch.Results[1].CanvasNote);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AUnionOverTheMemoryLimitFallsBackToSeparateCanvases()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // Each filter fits one million samples; the two together do not.
            string[] Run(string name, int start, int minute) => [.. Enumerable.Range(0, 15).Select(index =>
                WriteSky(directory, $"{name}-{index:D2}.fits", Sky, start + index * 150, minute + index, strip: 4600))];
            string[] first = Run("first", 0, 0), second = Run("second", 2100, 20);
            ImageStackOptions options = Expanded(removeTransients: false);
            options.MaximumCanvasMegasamples = 1;
            ImageStackBatchResult batch = await ImageStackService.StackBatchAsync(
                Jobs(directory, "limited", string.Empty, options, first, second), null);
            Assert.Equal([15, 15], batch.Results.Select(result => result.AcceptedFrames));
            Assert.All(batch.Results, result =>
            {
                Assert.Contains("The filters could not share one canvas", result.MosaicWarning);
                Assert.Contains("exceeds the limit of", result.MosaicWarning);
            });
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task APickedReferenceAnchorsTheSharedGeometry()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] first = [.. TwoPanels.Select((left, index) => WriteSky(directory, $"first-{index}.fits", Sky, left, index))];
            string[] second = [.. Between.Select((left, index) => WriteSky(directory, $"second-{index}.fits", Sky, left, 10 + index))];
            ImageStackJob[] jobs = Jobs(directory, "picked", string.Empty, true, first, second);
            jobs[1] = jobs[1] with
            {
                Request = jobs[1].Request with { MosaicReferencePath = second[0], MosaicReferencePinned = true },
            };
            ImageStackBatchResult batch = await ImageStackService.StackBatchAsync(jobs, null);
            Assert.Equal([4, 3], batch.Results.Select(result => result.AcceptedFrames));
            Assert.All(batch.Results, result => Assert.Contains("geometry anchored on second-0.fits", result.CanvasNote));
            Assert.Contains("Using second-0.fits as the mosaic reference", batch.Results[1].CanvasNote);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void OnlyAnchorFailuresAreRetriedWithAnotherAnchor()
    {
        Assert.True(ImageStackService.IsAnchorFailure(new SeizaCoreException(
            "stacking error: cannot expand: 2 frame(s) could not join the overlapping mosaic; a.fits: no match")));
        Assert.True(ImageStackService.IsAnchorFailure(new SeizaCoreException(
            "stacking error: channel anchor could not join the shared canvas: no match")));
        var limit = new SeizaCoreException("stacking error: expanded canvas 10x10 exceeds the limit of 1 samples");
        Assert.False(ImageStackService.IsAnchorFailure(limit));
        Assert.True(ImageStackService.IsCanvasLimitFailure(limit));
        Assert.False(ImageStackService.IsAnchorFailure(new SeizaCoreException("a.fits could not be read")));
        Assert.False(ImageStackService.PreventsSharing(new SeizaCoreException("a.fits could not be read")));
        Assert.True(ImageStackService.PreventsSharing(limit));
        Assert.True(ImageStackService.PreventsSharing(new SeizaCoreException("stacking error: a.fits has a different channel count")));
        Assert.True(ImageStackService.IsAnchorFailure(new SeizaCoreException(
            "registration failed: reference frame has only 4 usable stars; need at least 6")));
    }

    [Fact]
    public void AFilterDoesNotRepeatWhatTheFilterBeforeItLeftOut()
    {
        const string union = "2 of 30 lights did not join the canvas, which holds 3 panels, and are rejected when pushed";
        const string six = "6 channel lights could not register or normalize on the shared canvas and will be rejected when pushed";
        Assert.Equal(6, ImageStackSession.OwnNotes([union, six], 0).Unplaced);
        (string[] notes, int unplaced) = ImageStackSession.OwnNotes([union, six], 2);
        Assert.Equal([union], notes);
        Assert.Equal(0, unplaced);
        // The same count twice is two filters, not one.
        (notes, unplaced) = ImageStackSession.OwnNotes([union, six, six], 2);
        Assert.Equal([union, six], notes);
        Assert.Equal(6, unplaced);
    }

    private sealed class FakePlan(int candidate, bool sample, int unplaced) : IAsyncDisposable
    {
        public int Candidate => candidate;
        public bool Sample => sample;
        public int Unplaced => unplaced;
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync() { Disposed = true; return default; }
    }

    private const int NoAnchor = -1, OverLimit = -2;

    /// <summary>
    /// Runs the choice over 300 lights with scripted plans: how many lights
    /// each candidate leaves out on the sample of 30 and in full.
    /// </summary>
    private static async Task<(ImageStackService.AnchorChoice<FakePlan>? Choice, SeizaCoreException? Failure, string Plans)> Choose(
        int[]? sampled, int[] full, bool limitIsFatal = false)
    {
        var opened = new List<FakePlan>();
        var plans = new List<string>();
        Task<FakePlan> Open(int candidate, bool sample)
        {
            // Never two canvases at once.
            Assert.All(opened, plan => Assert.True(plan.Disposed));
            plans.Add($"{(sample ? "s" : "f")}{candidate}");
            int unplaced = (sample ? sampled! : full)[candidate];
            if (unplaced == NoAnchor) throw new SeizaCoreException("cannot expand: 1 frame(s) could not join the overlapping mosaic");
            if (unplaced == OverLimit) throw new SeizaCoreException("expanded canvas 9x9 exceeds the limit of 1 samples");
            opened.Add(new FakePlan(candidate, sample, unplaced));
            return Task.FromResult(opened[^1]);
        }
        ImageStackService.AnchorChoice<FakePlan>? choice = null;
        SeizaCoreException? failure = null;
        try
        {
            choice = await ImageStackService.ChooseAnchorAsync(full.Length, sampled is not null, Open,
                (plan, lights) => new MosaicShortfall(plan.Unplaced, lights), (_, sample) => sample ? 30 : 300,
                limitIsFatal, null, CancellationToken.None);
            Assert.False(choice.Session.Disposed);
            Assert.False(choice.Session.Sample);
            Assert.Equal(choice.Winner, choice.Session.Candidate);
        }
        catch (SeizaCoreException exception) { failure = exception; }
        Assert.All(opened.Where(plan => plan != choice?.Session), plan => Assert.True(plan.Disposed));
        return (choice, failure, string.Join(" ", plans));
    }

    [Theory]
    // A good default is planned once, whatever the others would do.
    [InlineData(null, new[] { 5, 0, 0 }, 0, "f0")]
    [InlineData(new[] { 1, 0, 0 }, new[] { 5, 0, 0 }, 0, "s0 f0")]
    // The first that places nearly everything wins.
    [InlineData(null, new[] { 150, 5, 0 }, 1, "f0 f1")]
    [InlineData(null, new[] { NoAnchor, 5, 0 }, 1, "f0 f1")]
    [InlineData(new[] { 15, 1, 0 }, new[] { 150, 5, 0 }, 1, "s0 s1 f1")]
    // None does: the best one, when it is clearly better than the default.
    [InlineData(null, new[] { 200, 120, 90 }, 2, "f0 f1 f2 f2")]
    [InlineData(null, new[] { 50, 45, 40 }, 0, "f0 f1 f2 f0")]
    [InlineData(null, new[] { NoAnchor, 290, NoAnchor }, 1, "f0 f1 f2 f1")]
    // Barely under a tenth is no better than barely over it.
    [InlineData(null, new[] { 31, 29, 28 }, 0, "f0 f1 f2 f0")]
    // A sample that condemns every anchor settles nothing.
    [InlineData(new[] { 15, 15, 15 }, new[] { 0, 0, 0 }, 0, "s0 s1 s2 f0")]
    [InlineData(new[] { 15, 15, 15 }, new[] { 150, 0, 0 }, 1, "s0 s1 s2 f0 f1")]
    [InlineData(new[] { 15, 15, 9 }, new[] { 150, 0, 60 }, 2, "s0 s1 s2 f0 f2")]
    [InlineData(new[] { NoAnchor, NoAnchor, NoAnchor }, new[] { 0, 0, 0 }, 0, "s0 s1 s2 f0")]
    [InlineData(new[] { 15, 15, 15 }, new[] { 150, 140, 0 }, 0, "s0 s1 s2 f0 f1 f0")]
    // An anchor that needs too large a canvas loses to a default that fits.
    [InlineData(null, new[] { 150, OverLimit, OverLimit }, 0, "f0 f1 f2 f0")]
    [InlineData(new[] { 15, 1, 0 }, new[] { 150, OverLimit, 0 }, 2, "s0 s1 f1 f0 f2")]
    public async Task TheAnchorIsReplacedOnlyByAClearlyBetterOne(int[]? sampled, int[] full, int winner, string plans)
    {
        var result = await Choose(sampled, full);
        Assert.Null(result.Failure);
        Assert.Equal((winner, plans), (result.Choice!.Winner, result.Plans));
    }

    [Fact]
    public async Task AnchorFailuresAndLimitsSayWhatThePersonCanActOn()
    {
        string[] names = ["a.fits", "b.fits", "c.fits"];
        // Nothing anchors: the default's own failure, or the limit when there is one.
        Assert.Contains("could not join", (await Choose(null, [NoAnchor, NoAnchor, NoAnchor])).Failure!.Message);
        Assert.Contains("could not join", (await Choose([NoAnchor, NoAnchor, NoAnchor], [NoAnchor, NoAnchor, NoAnchor])).Failure!.Message);
        Assert.Contains("exceeds the limit", (await Choose(null, [NoAnchor, OverLimit, NoAnchor])).Failure!.Message);
        // The default's own limit is final, and any limit is when sharing can be given up instead.
        Assert.Equal("f0", (await Choose(null, [OverLimit, 0, 0])).Plans);
        Assert.Equal("f0 f1", (await Choose(null, [150, OverLimit, 0], limitIsFatal: true)).Plans);

        ImageStackService.AnchorChoice<FakePlan> kept = (await Choose(null, [150, OverLimit, OverLimit])).Choice!;
        Assert.Contains("Raise the canvas limit", ImageStackService.AnchorNote(kept, names));
        Assert.Equal("On a sample of 30 lights, anchoring the mosaic on a.fits left 15 of 30 lights off the canvas, so the canvas is anchored on b.fits instead.",
            ImageStackService.AnchorNote((await Choose([15, 1, 0], [150, 5, 0])).Choice!, names));
        Assert.Equal("Anchoring the mosaic on a.fits left 150 of 300 lights off the canvas, so the canvas is anchored on b.fits instead.",
            ImageStackService.AnchorNote((await Choose(null, [150, 5, 0])).Choice!, names));
        Assert.Null(ImageStackService.AnchorNote((await Choose(null, [5, 0, 0])).Choice!, names));
    }

    [Fact]
    public async Task AStarlessLightIsPassedOverAsAnAnchor()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The newest light is clouded out, and so is the next candidate.
            string[] cloudy = [.. Enumerable.Range(0, 8).Select(index =>
                WriteSky(directory, $"light-{index}.fits", Sky, index * 3, index, stars: index is not (7 or 3)))];
            string[] other = [.. Between.Select((left, index) => WriteSky(directory, $"other-{index}.fits", Sky, left, 20 + index))];
            foreach (string? key in new[] { null, string.Empty })
            {
                ImageStackBatchResult batch = await StackAsync(directory, $"cloud{key?.Length}", key, cloudy, other);
                Assert.Equal((6, 2), (batch.Results[0].AcceptedFrames, batch.Results[0].RejectedFrames));
                Assert.Equal(3, batch.Results[1].AcceptedFrames);
                Assert.Contains("light-7.fits", batch.Results[0].MosaicWarning);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AFilterWhoseNewestLightIsAloneKeepsItsOtherLightsOnTheSharedCanvas()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] wide = [.. ThreePanels.Select((left, index) => WriteSky(directory, $"wide-{index}.fits", Sky, left, index))];
            // Every light registers on the canvas, but the newest shares no
            // pixels with the rest to match brightness by.
            string[] narrow =
            [
                .. Enumerable.Range(0, 5).Select(index => WriteSky(directory, $"narrow-{index}.fits", Sky, 300 + index, 10 + index)),
                WriteSky(directory, "alone.fits", Sky, 0, 30),
            ];
            foreach (string[][] order in new[] { new[] { wide, narrow }, new[] { narrow, wide } })
            {
                int index = order[0] == narrow ? 0 : 1;
                ImageStackBatchResult batch = await StackAsync(directory, $"alone-{index}", string.Empty, order);
                Assert.Equal((5, 1), (batch.Results[index].AcceptedFrames, batch.Results[index].RejectedFrames));
                Assert.Equal((6, 0), (batch.Results[1 - index].AcceptedFrames, batch.Results[1 - index].RejectedFrames));
                Assert.Equal(Dimensions(batch.Results[0].OutputPath), Dimensions(batch.Results[1].OutputPath));
                Assert.Contains("alone.fits left 5 of this filter's 6 lights off the shared canvas", batch.Results[index].MosaicWarning);
                // The other output does not claim this filter's losses.
                Assert.DoesNotContain("channel lights could not register", batch.Results[1 - index].CanvasNote);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AFilterThatMostlyLiesElsewhereGetsItsOwnCanvas()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] wide = [.. Enumerable.Range(0, 20).Select(index => WriteSky(directory, $"wide-{index}.fits", Sky, index * 2, index))];
            string[] stray =
            [
                WriteSky(directory, "stray-0.fits", Sky, 4, 30),
                WriteSky(directory, "stray-1.fits", OtherSky, 0, 31),
                WriteSky(directory, "stray-2.fits", OtherSky, 3, 32),
            ];
            ImageStackBatchResult batch = await StackAsync(directory, "elsewhere", string.Empty, wide, stray);
            Assert.Equal(20, batch.Results[0].AcceptedFrames);
            Assert.Equal((2, 1), (batch.Results[1].AcceptedFrames, batch.Results[1].RejectedFrames));
            Assert.Contains("only 1 of its 3 lights fit there", batch.Results[1].MosaicWarning);
            Assert.DoesNotContain("One canvas shared", batch.Results[0].CanvasNote);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task MonochromeAndColorFiltersAreStackedSeparately()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] mono = [.. Enumerable.Range(0, 3).Select(index => WriteSky(directory, $"mono-{index}.fits", Sky, index * 4, index))];
            string[] color = [.. Enumerable.Range(0, 3).Select(index => WriteSky(directory, $"color-{index}.fits", Sky, index * 4, 10 + index, channels: 3))];
            ImageStackBatchResult batch = await StackAsync(directory, "mixed", string.Empty, mono, color);
            Assert.Equal([3, 3], batch.Results.Select(result => result.AcceptedFrames));
            Assert.All(batch.Results, result => Assert.Contains("has a different channel count", result.MosaicWarning));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task EachFilterOnASharedCanvasUsesItsOwnFlat()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The filters are vignetted in opposite directions.
            double Left(int x) => 0.6 + 0.4 * x / Side;
            double Right(int x) => 1.0 - 0.4 * x / Side;
            string[] first = [.. Enumerable.Range(0, 3).Select(index => WriteSky(directory, $"first-{index}.fits", Sky, index * 4, index, vignette: Left))];
            string[] second = [.. Enumerable.Range(0, 3).Select(index => WriteSky(directory, $"second-{index}.fits", Sky, index * 4, 10 + index, vignette: Right))];
            ImageStackJob[] jobs = Jobs(directory, "flat", string.Empty, true, first, second);
            jobs[0] = jobs[0] with { Request = jobs[0].Request with { Calibration = new ImageStackCalibration
                { FlatPath = WriteSky(directory, "flat-first.fits", Sky, 0, 40, stars: false, vignette: Left, type: "Flat Frame") } } };
            jobs[1] = jobs[1] with { Request = jobs[1].Request with { Calibration = new ImageStackCalibration
                { FlatPath = WriteSky(directory, "flat-second.fits", Sky, 0, 41, stars: false, vignette: Right, type: "Flat Frame") } } };
            ImageStackBatchResult batch = await ImageStackService.StackBatchAsync(jobs, null);
            Assert.All(batch.Results, result =>
            {
                Assert.Equal(3, result.AcceptedFrames);
                double ratio = Median(result.OutputPath, 20) / Median(result.OutputPath, 200);
                Assert.InRange(ratio, 0.95, 1.05);
            });
        }
        finally { Directory.Delete(directory, recursive: true); }

        static float Median(string path, int left)
        {
            ImageSourceWindow window = ImageSourceService.ReadWindow(path, left, 40, 30, 150);
            float[] values = [.. window.Values.Take(30 * 150).Where(float.IsFinite).Order()];
            return values[values.Length / 2];
        }
    }

    [Fact]
    public async Task AFilterThatFailsLaterLeavesTheOutputBeforeItSaved()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] first = [.. TwoPanels.Select((left, index) => WriteSky(directory, $"first-{index}.fits", Sky, left, index))];
            string[] second = [.. Between.Select((left, index) => WriteSky(directory, $"second-{index}.fits", Sky, left, 10 + index))];
            var progress = new ImmediateProgress(update =>
            {
                // The union read it; it is gone when the filter is placed.
                if (update.Message.Contains("Placing Middle", StringComparison.Ordinal)) File.Delete(second[0]);
            });
            ImageStackBatchFailureException failure = await Assert.ThrowsAsync<ImageStackBatchFailureException>(() =>
                ImageStackService.StackBatchAsync(Jobs(directory, "late", string.Empty, true, first, second), progress));
            string saved = Path.Combine(directory, "late-0.fits");
            Assert.True(File.Exists(saved));
            Assert.Contains("late-0.fits", failure.Message);
            Assert.False(File.Exists(Path.Combine(directory, "late-1.fits")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task APickedReferenceThatConnectsNothingIsNotReplacedOnASharedCanvas()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] first = [.. TwoPanels.Select((left, index) => WriteSky(directory, $"first-{index}.fits", Sky, left, index))];
            string[] second =
            [
                .. Between.Select((left, index) => WriteSky(directory, $"second-{index}.fits", Sky, left, 10 + index)),
                WriteSky(directory, "elsewhere.fits", OtherSky, 0, 30),
            ];
            ImageStackJob[] jobs = Jobs(directory, "stuck", string.Empty, true, first, second);
            jobs[1] = jobs[1] with
            {
                Request = jobs[1].Request with { MosaicReferencePath = second[^1], MosaicReferencePinned = true },
            };
            // The other filter is still written, on its own canvas.
            await Assert.ThrowsAsync<ImageStackBatchFailureException>(() => ImageStackService.StackBatchAsync(jobs, null));
            Assert.True(File.Exists(Path.Combine(directory, "stuck-0.fits")));
            Assert.False(File.Exists(Path.Combine(directory, "stuck-1.fits")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ASingleOutputWithASharedKeyPlansItsOwnCanvas()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] lights = [.. Enumerable.Range(0, 3).Select(index => WriteSky(directory, $"light-{index}.fits", Sky, index * 4, index))];
            ImageStackBatchResult batch = await StackAsync(directory, "single", string.Empty, lights);
            ImageStackResult result = Assert.Single(batch.Results);
            Assert.Equal(3, result.AcceptedFrames);
            Assert.DoesNotContain("One canvas shared", result.CanvasNote);
            Assert.Contains("Newest first, starting with light-2.fits", result.CanvasNote);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class RealMosaicFactAttribute : FactAttribute
    {
        public RealMosaicFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_FILTER_LISTS") is null)
                Skip = "Set SEIZA_TEST_MOSAIC_FILTER_LISTS to a folder of text files, one per filter, each listing that filter's lights.";
        }
    }

    // Matching keeps every registered frame beside the output: about four
    // bytes per pixel per light. Skipping the replay reads each light once less.
    private static bool MatchBackgrounds => Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_MATCH_BACKGROUNDS") is not null;
    private static bool SkipReplay => !MatchBackgrounds && Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_SKIP_REPLAY") is not null;

    /// <summary>
    /// A multi-panel, multi-filter project from disk. Lists are stacked in
    /// name order, so name the filter with the awkward newest light first to
    /// exercise the anchor check.
    /// </summary>
    [RealMosaicFact]
    public async Task RealFiltersShareOneGridAndKeepNearlyEveryLight()
    {
        string source = Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_FILTER_LISTS")!;
        string[][] filters = Directory.GetFiles(source, "*.txt").Order(StringComparer.Ordinal)
            .Select(list => File.ReadAllLines(list).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray())
            .ToArray();
        Assert.True(filters.Length >= 2);
        string directory = Directory.CreateTempSubdirectory("seiza-real-mosaic-").FullName;
        try
        {
            var reports = new List<string>();
            ImageStackBatchResult batch = await StackAsync(directory, "real", string.Empty, filters, reports,
                removeTransients: !SkipReplay, matchBackgrounds: MatchBackgrounds, real: true);
            Console.WriteLine(string.Join(Environment.NewLine, reports.Where(message => !message.Contains(".fit", StringComparison.OrdinalIgnoreCase)).Distinct()));
            foreach (ImageStackResult result in batch.Results)
            {
                Console.WriteLine($"{Path.GetFileName(result.OutputPath)}: {Dimensions(result.OutputPath)}, " +
                    $"{result.AcceptedFrames} accepted, {result.RejectedFrames} rejected. {result.MosaicWarning} {result.CanvasNote}");
            }
            Console.WriteLine($"Peak working set {Environment.WorkingSet / 1e9:F1} GB at the end; " +
                $"peak {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1e9:F1} GB");
            Assert.Single(batch.Results.Select(result => Dimensions(result.OutputPath)).Distinct());
            Assert.All(batch.Results, result =>
                Assert.False(new MosaicShortfall(result.RejectedFrames, result.AcceptedFrames + result.RejectedFrames).Excessive,
                    $"{Path.GetFileName(result.OutputPath)}: {result.MosaicWarning}"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [RealMosaicFact]
    public async Task EachRealFilterAloneKeepsNearlyEveryLight()
    {
        string source = Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_FILTER_LISTS")!;
        string directory = Directory.CreateTempSubdirectory("seiza-real-mosaic-").FullName;
        try
        {
            foreach (string list in Directory.GetFiles(source, "*.txt").Order(StringComparer.Ordinal))
            {
                string[] lights = File.ReadAllLines(list).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
                ImageStackBatchResult batch = await StackAsync(directory, Path.GetFileNameWithoutExtension(list), null, [lights], null,
                    removeTransients: !SkipReplay, matchBackgrounds: MatchBackgrounds, real: true);
                ImageStackResult result = Assert.Single(batch.Results);
                Console.WriteLine($"{Path.GetFileName(result.OutputPath)}: {Dimensions(result.OutputPath)}, " +
                    $"{result.AcceptedFrames} accepted, {result.RejectedFrames} rejected. {result.MosaicWarning} {result.CanvasNote}");
                Assert.False(new MosaicShortfall(result.RejectedFrames, lights.Length).Excessive, result.MosaicWarning);
            }
            Console.WriteLine($"Peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1e9:F1} GB");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    internal sealed class ImmediateProgress(Action<ImageStackProgress> report) : IProgress<ImageStackProgress>
    {
        public void Report(ImageStackProgress value) => report(value);
    }

    // Synthetic mosaics fit a small fixed canvas limit; real ones budget from memory.
    private static ImageStackOptions Expanded(bool removeTransients = true, bool matchBackgrounds = false, bool real = false) => new()
    {
        CanvasMode = StackCanvasMode.Expanded,
        MaximumCanvasMegasamples = real ? null : 8,
        RemoveTransients = removeTransients || matchBackgrounds,
        MatchMosaicBackgrounds = matchBackgrounds,
        // Real runs use the GPU as the app does, unless told otherwise.
        UseGpu = real && Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_CPU") is null,
    };

    private static readonly string[] Titles = ["Wide", "Middle", "Third", "Fourth"];

    internal static ImageStackJob[] Jobs(string directory, string name, string? sharedKey, bool removeTransients,
        params string[][] filters) => Jobs(directory, name, sharedKey, Expanded(removeTransients), filters);

    private static ImageStackJob[] Jobs(string directory, string name, string? sharedKey, ImageStackOptions options,
        params string[][] filters) => filters.Select((lights, index) => new ImageStackJob(
            new ImageStackGroup($"filter-{index}", null, lights) { FieldTitle = Titles[index] },
            new ImageStackRequest(lights, Path.Combine(directory, $"{name}-{index}.fits"), options, new ImageStackCalibration())
            {
                SharedCanvasKey = sharedKey,
            })).ToArray();

    private static Task<ImageStackBatchResult> StackAsync(string directory, string name, string? sharedKey, params string[][] filters) =>
        StackAsync(directory, name, sharedKey, filters, null);

    private static Task<ImageStackBatchResult> StackAsync(string directory, string name, string? sharedKey, string[][] filters,
        List<string>? reports, bool removeTransients = true, bool matchBackgrounds = false, bool real = false) =>
        ImageStackService.StackBatchAsync(
            Jobs(directory, name, sharedKey, Expanded(removeTransients, matchBackgrounds, real), filters),
            reports is null ? null : new ImmediateProgress(update =>
            {
                lock (reports)
                {
                    reports.Add(update.Message);
                    // A real project can run for hours; follow it in this file.
                    if (real && Environment.GetEnvironmentVariable("SEIZA_TEST_MOSAIC_PROGRESS") is string log)
                        File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {update.CompletedFrames}/{update.TotalFrames} +{update.AcceptedFrames} -{update.RejectedFrames} {update.Message}{Environment.NewLine}");
                }
            }));

    private static (int Width, int Height) Dimensions(string path)
    {
        ImageSourceWindow window = ImageSourceService.ReadWindow(path, 0, 0, 1, 1);
        return (window.ImageWidth, window.ImageHeight);
    }

    private static (int X, int Y) BrightestPixel(string path, int left, int width)
    {
        ImageSourceWindow window = ImageSourceService.ReadWindow(path, left, 0, width, Side - 40);
        int best = 0;
        for (int index = 1; index < window.Width * window.Height; index++)
        {
            float value = window.Values[index];
            if (float.IsFinite(value) && !(value <= window.Values[best])) best = index;
        }
        return (left + best % window.Width, best / window.Width);
    }

    /// <summary>
    /// One exposure of a strip of synthetic sky, starting <paramref name="left"/>
    /// pixels along it. Exposures of the same sky register where they overlap;
    /// a different sky shares no stars. A later <paramref name="minute"/> is newer.
    /// </summary>
    internal static string WriteSky(string directory, string name, int sky, int left, int minute, int strip = 720, int side = Side,
        bool stars = true, int channels = 1, Func<int, double>? vignette = null, string type = "Light Frame")
    {
        const int headerBytes = 2880;
        string path = Path.Combine(directory, name);
        var pixels = new double[side * side];
        var noise = new Random(unchecked(sky * 1_000_003 + left * 1_009 + minute * 31 + 17));
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
            pixels[y * side + x] = 1000 + (x + left) * 0.02 + y * 0.03 + (noise.NextDouble() - 0.5) * 40;

        // About fifty irregular stars in every exposure-sized stretch.
        var positions = new Random(4000 + sky);
        for (int star = 0; stars && star < 50 * strip / side; star++)
        {
            double starX = positions.NextDouble() * strip - left;
            double starY = 12 + positions.NextDouble() * (side - 24);
            double peak = 3000 + positions.NextDouble() * 5000;
            for (int y = Math.Max(0, (int)starY - 9); y < Math.Min(side, (int)starY + 10); y++)
            for (int x = Math.Max(0, (int)starX - 9); x < Math.Min(side, (int)starX + 10); x++)
            {
                double dx = x - starX, dy = y - starY;
                pixels[y * side + x] += peak * Math.Exp(-(dx * dx + dy * dy) / 5.12);
            }
        }

        if (vignette is not null)
        {
            for (int index = 0; index < pixels.Length; index++) pixels[index] *= vignette(index % side);
        }

        byte[] fits = new byte[headerBytes + (channels * side * side * sizeof(float) + 2879) / 2880 * 2880];
        Array.Fill(fits, (byte)' ', 0, headerBytes);
        string[] cards =
        [
            "SIMPLE  =                    T",
            "BITPIX  =                  -32",
            $"NAXIS   = {(channels == 1 ? 2 : 3),20}",
            $"NAXIS1  = {side,20}",
            $"NAXIS2  = {side,20}",
            .. channels == 1 ? Array.Empty<string>() : [$"NAXIS3  = {channels,20}"],
            "EXPTIME =                   60",
            $"IMAGETYP= '{type}'",
            $"DATE-OBS= '2026-03-01T{minute / 60:D2}:{minute % 60:D2}:00'",
            "END",
        ];
        for (int index = 0; index < cards.Length; index++)
            Encoding.ASCII.GetBytes(cards[index].PadRight(80)).CopyTo(fits, index * 80);
        for (int index = 0; index < channels * pixels.Length; index++)
        {
            BinaryPrimitives.WriteSingleBigEndian(
                fits.AsSpan(headerBytes + index * sizeof(float), sizeof(float)), (float)pixels[index % pixels.Length]);
        }
        File.WriteAllBytes(path, fits);
        return path;
    }
}

[CollectionDefinition(nameof(NativeStackCount), DisableParallelization = true)]
public sealed class NativeStackCount;

/// <summary>Counts native stacks across the process, so it runs alone.</summary>
[Collection(nameof(NativeStackCount))]
public sealed class SharedMosaicCanvasReleaseTests
{
    [Fact]
    public async Task CancellingWithTwoStacksOpenReleasesBothAndWritesNothing()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] first = [.. Enumerable.Range(0, 3).Select(index => SharedMosaicCanvasTests.WriteSky(
                directory, $"first-{index}.fits", SharedMosaicCanvasTests.Sky, index * 4, index))];
            string[] second = [.. Enumerable.Range(0, 3).Select(index => SharedMosaicCanvasTests.WriteSky(
                directory, $"second-{index}.fits", SharedMosaicCanvasTests.Sky, 40 + index * 4, 10 + index))];
            using var cancellation = new CancellationTokenSource();
            int before = SafeLiveStackerHandle.OpenCount, during = 0;
            bool placing = false;
            var progress = new SharedMosaicCanvasTests.ImmediateProgress(update =>
            {
                // The report after "Placing" comes once the second stack is open.
                if (placing && !cancellation.IsCancellationRequested)
                {
                    during = SafeLiveStackerHandle.OpenCount - before;
                    cancellation.Cancel();
                }
                placing |= update.Message.Contains("Placing Middle", StringComparison.Ordinal);
            });
            await Assert.ThrowsAsync<ImageStackBatchCanceledException>(() => ImageStackService.StackBatchAsync(
                SharedMosaicCanvasTests.Jobs(directory, "cancelled", string.Empty, true, first, second), progress, cancellation.Token));
            Assert.Equal(2, during);
            Assert.Equal(before, SafeLiveStackerHandle.OpenCount);
            Assert.Empty(Directory.EnumerateFiles(directory, "cancelled-*.fits"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
