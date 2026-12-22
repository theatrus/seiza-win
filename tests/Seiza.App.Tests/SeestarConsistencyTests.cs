using Seiza.App.Services;
using Xunit;

namespace Seiza.App.Tests;

public sealed class SeestarConsistencyTests
{
    [Fact]
    public void AddingLightsRechecksOnlyTheirFoldersAndIgnoresDuplicates()
    {
        string[] first = [@"D:\sky\a.fit", @"D:\other\b.fit", @"D:\sky\reject\c.fit"];
        string[] added = [@"D:\SKY\d.fit", @"D:\sky\D.fit"];
        Assert.Equal(new[] { added[0], first[0] }, SeestarScreen.ReviewPaths(added, first));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void MosaicEdgeNeedsRegisteredDimmingOnlyWhereSkyOverlaps(int side)
    {
        const int w = 54, h = 96;
        var map = new float[w * h];
        bool Remains() => SeestarScreen.EdgeRemainsAfterRegistration(map, w, h, side);
        Assert.False(Remains());
        for (int i = 0; i < map.Length; i++)
        {
            int x = i % w, y = i / w;
            int depth = side switch { 0 => y, 1 => h - 1 - y, 2 => x, _ => w - 1 - x };
            if (depth == 2) map[i] = .6f;
        }
        Assert.True(Remains());
        Array.Fill(map, float.NaN);
        Assert.True(Remains());
    }

    private static float[] BinnedSky(Func<int, int, float> value)
    {
        var bins = new float[270 * 480];
        for (int i = 0; i < bins.Length; i++)
            bins[i] = value(i % 270 / 5, i / 270 / 5);
        return bins;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ExtendedShadowWorksAcrossOrientationsAndRespectsSelection(int direction)
    {
        var bins = BinnedSky((x, y) =>
        {
            int offset = direction switch { 0 => x - 20, 1 => y - 30, _ => x - y / 2 };
            return Math.Abs(offset) <= 1 ? 72 : 80;
        });
        var field = SeestarScreen.Analyze(Enumerable.Repeat(80f, 54 * 96).ToArray(),
            54, 96, 20, bins, 270, 480);
        Assert.True(field.ConnectedShadow);
        Assert.Equal(0f, field.Peak);
        var result = SeestarScreen.Review(["a.fit"], _ => new(field, "LP"), CancellationToken.None)["a.fit"];
        Assert.True(result.Obstructed);
        Assert.False(result.Select());
        Assert.True(result.Select(excludeShadows: false));
        Assert.False((result with { RejectFolder = true }).Select(excludeShadows: false));
    }

    private static SeestarScreen.Field ShadowField(Func<int, int, float> value) =>
        SeestarScreen.Analyze(Enumerable.Repeat(100f, 54 * 96).ToArray(),
            54, 96, 20, BinnedSky(value), 270, 480);

    [Theory]
    [InlineData(1, true)]
    [InlineData(10, false)]
    public void BranchNeedsAlignedSegments(int shift, bool expected)
    {
        var field = ShadowField((x, y) =>
            (y is >= 20 and <= 28 && Math.Abs(x - 25) <= 1) ||
            (y is >= 33 and <= 41 && Math.Abs(x - 25 - shift) <= 1) ? 94 : 100);
        Assert.False(field.ConnectedShadow);
        var result = SeestarScreen.Review(["a.fit"], _ => new(field, "LP"), CancellationToken.None)["a.fit"];
        Assert.Equal(expected, result.GapShadow);
        Assert.Equal(expected, result.Obstructed);
        Assert.True(result.Select(excludeShadows: false));
    }

    [Theory]
    [InlineData(1, 0, "LP", 2, true)]
    [InlineData(0, 0, "LP", 2, false)]
    [InlineData(1, 1, "LP", 2, false)]
    [InlineData(1, 0, "IR", 2, false)]
    [InlineData(1, 0, "LP", 20, false)]
    public void FaintMotionNeedsThreeNearbyFramesAndDriftRelativeToStars(
        int drift, int skyDrift, string filter, int last, bool expected)
    {
        var stars = Sample(40).Field!.Stars;
        var frames = new Dictionary<string, SeestarScreen.Exposure>();
        for (int i = 0; i < 3; i++)
        {
            var field = ShadowField((x, y) => y is >= 20 and <= 49 && Math.Abs(x - 25 - drift * i) <= 1
                ? 98 : 100);
            frames.Add(Capture(i == 2 ? last : i), new(field with
            {
                Stars = stars.Select(s => s with { X = s.X + i * skyDrift }).ToArray()
            }, i == 1 ? filter : "LP"));
        }
        var results = SeestarScreen.Review(frames.Keys.Reverse(), p => frames[p], CancellationToken.None);
        Assert.All(results.Values, r =>
        {
            Assert.Equal(expected, r.MovingShadow);
            Assert.Equal(expected, r.Obstructed);
            Assert.True(r.Select(excludeShadows: false));
        });
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(5, true)]
    [InlineData(12, false)]
    public void BroadShadowNeedsClearSkyOnBothSides(int halfWidth, bool expected)
    {
        var field = ShadowField((x, y) => Math.Abs(x - 25) <= halfWidth ? 98 : 100);
        var result = SeestarScreen.Review(["a.fit"], _ => new(field, "LP"), CancellationToken.None)["a.fit"];
        Assert.False(result.ConnectedShadow);
        Assert.False(result.GapShadow);
        Assert.Equal(expected, result.MultiscaleShadow);
        Assert.Equal(expected, result.Obstructed);
        Assert.True(result.Select(excludeShadows: false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TransientEdgeNeedsNearbySupportAndClearControls(int side)
    {
        var stars = Sample(40).Field!.Stars;
        var clear = ShadowField((_, _) => 100) with { Stars = stars };
        var shadow = ShadowField((x, y) =>
        {
            int depth = side switch { 0 => y, 1 => 95 - y, 2 => x, _ => 53 - x };
            return depth < 4 ? 97 : 100;
        }) with { Stars = stars };
        var paths = Enumerable.Range(0, 12).Select(i => Capture(i)).ToArray();
        SeestarLight Review(Func<int, bool> affected, string filter = "LP", int index = 5)
        {
            return SeestarScreen.Review(paths, p =>
            {
                int i = Array.IndexOf(paths, p);
                return new(affected(i) ? shadow : clear, i == 6 ? filter : "LP");
            }, CancellationToken.None)[paths[index]];
        }

        var result = Review(i => i is 5 or 6);
        Assert.True(result.EdgeShadow);
        Assert.True(result.Obstructed);
        Assert.True(result.Select(excludeShadows: false));
        Assert.False(Review(i => i is 5 or 6, index: 4).Obstructed);
        Assert.False(Review(i => i is 5 or 6, "IR").Obstructed);
        Assert.False(Review(i => i == 5).Obstructed);
        Assert.False(Review(_ => true).Obstructed);
    }

    [Fact]
    public void EdgeCheckIgnoresGradientsAndContaminatedReferences()
    {
        var stars = Sample(40).Field!.Stars;
        var paths = Enumerable.Range(0, 12).Select(i => Capture(i)).ToArray();
        var clear = ShadowField((_, _) => 100);
        var gradient = ShadowField((x, _) => 92 + .3f * x);
        var vignette = ShadowField((x, _) => x < 4 ? 97 : 100);
        var obstructed = ShadowField((x, _) => x is >= 8 and <= 13 ? 80 : 100);

        SeestarLight Check(SeestarScreen.Field candidate, SeestarScreen.Field reference) =>
            SeestarScreen.Review(paths, p => new((Array.IndexOf(paths, p) < 4 ? reference : candidate)
                with { Stars = stars }, "LP"), CancellationToken.None)[paths[5]];

        Assert.False(Check(gradient, clear).EdgeShadow);
        Assert.False(Check(vignette, obstructed).EdgeShadow);
        Assert.True(Check(vignette, clear).EdgeShadow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedCurveRequiresTransientSupportAcrossItsLength(bool horizontal)
    {
        var clear = ShadowField((_, _) => 100);
        SeestarScreen.Field Branch(int middle) => ShadowField((x, y) =>
        {
            int along = (horizontal ? x : y) - 10;
            int across = horizontal ? y : x;
            bool segment = along is >= -2 and <= 5 or >= 13 and <= 19 or >= 27 and <= 34;
            int center = 22 + (int)Math.Round(along * (32 - along) / 64.0);
            if (along is >= 13 and <= 19) center += middle;
            return segment && Math.Abs(across - center) <= 1 ? 98 : 100;
        });
        var paths = Enumerable.Range(0, 9).Select(i => Capture(i)).ToArray();
        SeestarLight Review(SeestarScreen.Field branch, int count, string filter = "LP") =>
            SeestarScreen.Review(paths, p => new(Array.IndexOf(paths, p) < count ? branch : clear,
                p == paths[1] ? filter : "LP"), CancellationToken.None)[paths[0]];

        var aligned = Branch(0);
        var result = Review(aligned, 2);
        Assert.True(result.CurveShadow);
        Assert.True(result.Obstructed);
        Assert.True(result.Select(excludeShadows: false));
        Assert.False(Review(aligned, 1).Obstructed);
        Assert.False(Review(aligned, 2, "IR").Obstructed);
        Assert.False(Review(aligned, paths.Length).Obstructed);
        Assert.False(Review(Branch(13), 2).Obstructed);
    }

    [Theory]
    [InlineData(0, 4, true)]
    [InlineData(14, 4, true)]
    [InlineData(14, 2, false)]
    [InlineData(14, 14, false)]
    [InlineData(40, 4, false)]
    public void RegisteredShadowRequiresLocalCoverageAndTransientSupport(int shift, int affected, bool expected)
    {
        var paths = Enumerable.Range(0, 14).Select(i => Capture(i, "10.0s")).ToArray();
        var field = Sample(40).Field!;
        SeestarScreen.Exposure Read(string path)
        {
            int i = Array.IndexOf(paths, path);
            int dx = i < 4 ? 0 : shift;
            var sky = Enumerable.Repeat(1f, 54 * 96).ToArray();
            if (i < affected)
                for (int y = 15; y < 59; y++)
                    for (int x = 19; x <= 21; x++) sky[y * 54 + x + dx] = .96f;
            return new(field with
            {
                Normalized = sky,
                Stars = field.Stars.Where(s => s.X + dx < 54)
                    .Select(s => s with { X = s.X + dx }).ToArray()
            }, "LP");
        }
        var results = SeestarScreen.Review(paths.Reverse(), Read, CancellationToken.None);
        var result = results[paths[1]];
        Assert.Equal(expected, result.RegisteredShadow != null);
        Assert.Equal(expected, result.Obstructed);
        Assert.True(result.Select(excludeShadows: false));
        Assert.False(results[paths[^1]].Obstructed);
    }

    [Fact]
    public void DisconnectedSpotsAndOneSidedGradientsDoNotMakeAnExtendedShadow()
    {
        var spots = BinnedSky((x, y) => x is >= 24 and <= 26 && y % 16 < 9 ? 72 : 80);
        Assert.False(SeestarScreen.HasConnectedShadow(spots, 270, 480));
        var gradient = BinnedSky((x, y) => 80 + x + y);
        Assert.False(SeestarScreen.HasConnectedShadow(gradient, 270, 480));
        var edge = BinnedSky((x, _) => x < 3 ? 72 : 80);
        Assert.False(SeestarScreen.HasConnectedShadow(edge, 270, 480));
    }

    [Fact]
    public void FaintShadowNeedsSpatialSupportAboveTheMeasuredNoise()
    {
        const int width = 1080, height = 1920;
        var random = new Random(831);
        var pixels = new float[width * height];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = 80 + random.Next(-30, 31);

        SeestarScreen.Field Measure() => SeestarScreen.Measure(pixels, width, height);
        Assert.True(Measure().Peak < SeestarScreen.Threshold);
        for (int y = 100; y < 120; y++)
            for (int x = 100; x < 160; x++) pixels[y * width + x] *= .75f;
        Assert.True(Measure().Peak < SeestarScreen.Threshold);
        for (int y = 120; y < height; y++)
            for (int x = 100; x < 160; x++) pixels[y * width + x] *= .75f;
        var shadow = Measure();
        Assert.True(shadow.Peak >= SeestarScreen.Threshold);
        Assert.False(shadow.ThinTrail);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void NarrowStreakDoesNotNeedADarkPatch(int slope)
    {
        const int width = 1080, height = 1920;
        var random = new Random(13);
        var pixels = new float[width * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 600 + random.Next(-32, 33);
        for (int y = 150; y < 850; y++)
        {
            int center = 540 + slope * (y - 500);
            for (int dx = -2; dx <= 2; dx++) pixels[y * width + center + dx] += 800;
        }
        var field = SeestarScreen.Measure(pixels, width, height);
        Assert.True(field.Peak < SeestarScreen.Threshold);
        var result = SeestarScreen.Review(["light.fit"], _ => new(field, "LP"), CancellationToken.None)["light.fit"];
        Assert.True(result.SevereTrail);
        Assert.False(result.Obstructed);
        Assert.False(result.Select(excludeShadows: false));
        Assert.True(result.Select(excludeTrails: false));
    }

    [Fact]
    public void AlignedButSeparatedStarsAreNotAContinuousTrail()
    {
        const int w = 1080, h = 1920;
        var random = new Random(17);
        var pixels = new float[w * h];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 300 + random.Next(-20, 21);
        for (int y = 25; y < h - 25; y += 32)
            for (int j = -3; j <= 3; j++)
                for (int x = 537; x < 544; x++) pixels[(y + j) * w + x] += 1200;
        Assert.False(SeestarScreen.Measure(pixels, w, h).ThinTrail);
    }

    private static SeestarScreen.Exposure Sample(int count, float background = 2000, int seed = 42,
        string filter = "LP")
    {
        var random = new Random(seed);
        var stars = Enumerable.Range(0, count).Select(_ =>
            new SeestarScreen.Star(random.NextSingle() * 54, random.NextSingle() * 96)).ToArray();
        return new(new(54, 96, 20, Enumerable.Repeat(background, 54 * 96).ToArray(),
            new float[54 * 96], 0, stars), filter);
    }

    private static string Capture(int index, string exposure = "30.0s")
    {
        var time = new DateTime(2026, 12, 18, 23, 30, 0).AddSeconds(30 * index);
        return FormattableString.Invariant($"Light_Test_{exposure}_LP_{time:yyyyMMdd-HHmmss}.fit");
    }

    [Theory]
    [InlineData(0, 25, 54)]
    [InlineData(53, 58, 54)]
    [InlineData(25, 0, 1)]
    [InlineData(25, 95, 1)]
    public void OnlySmallPersistentEdgeMarksWithMovingStarsClear(int x, int y, int along)
    {
        int center = y * 54 + x;
        var frames = new Dictionary<string, SeestarScreen.Exposure>();
        for (int i = -3; i <= 3; i++)
        {
            var field = Sample(49).Field! with { Peak = i == 0 ? .045f : .03f };
            for (int j = -1; j <= 1; j++)
            {
                field.Sky[center + j * along] = j == 0 ? 1910 : 1940;
                field.Drops[center + j * along] = field.Peak;
            }
            for (int j = 0; j < field.Stars.Length; j++)
                field.Stars[j] = field.Stars[j] with { X = field.Stars[j].X + i * .5f };
            frames.Add(Capture(i), new(field, "LP"));
        }
        SeestarLight Check() => SeestarScreen.Review(frames.Keys.Reverse(), p => frames[p],
            CancellationToken.None)[Capture(0)];
        var result = Check();
        Assert.True(result.PersistentEdge);
        Assert.False(result.MatchesSky);
        Assert.True(result.Select());
        Assert.False((result with { RejectFolder = true }).Select());

        var source = frames[Capture(0)].Field!;
        source.Drops[12 * 54 + 12] = .05f;
        Assert.True(Check().Obstructed);
        source.Drops[12 * 54 + 12] = 0;
        source.Sky[center + 2 * along] = 1850;
        Assert.True(Check().Obstructed);
        source.Sky[center + 2 * along] = 2000;
        var first = frames[Capture(-3)];
        frames[Capture(-3)] = first with { Filter = "IRCUT" };
        Assert.True(Check().Obstructed);
        frames[Capture(-3)] = first;
        first.Field!.Sky[center] = 2000;
        Assert.True(Check().Obstructed);
        first.Field.Sky[center] = 1910;
        foreach (var frame in frames.Values) source.Stars.CopyTo(frame.Field!.Stars, 0);
        Assert.True(Check().Obstructed);
    }

    private static SeestarScreen.Field Suspect()
    {
        var field = Sample(80).Field! with { Peak = .06f };
        for (int x = 0; x < 3; x++) field.Drops[x] = .06f;
        return field;
    }

    private static SeestarLight ReviewCandidate(SeestarScreen.Field source, int controls,
        float comparison = 2000, string filter = "LP")
    {
        var frames = Enumerable.Range(1, controls).ToDictionary(i => Capture(i),
            i => Sample(80, comparison, filter: filter));
        frames.Add(Capture(0), new(source, "LP"));
        return SeestarScreen.Review(frames.Keys, p => frames[p], CancellationToken.None)[Capture(0)];
    }

    [Fact]
    public void EdgeBrightnessRequiresFiveRegisteredFramesAndProtectsEveryTile()
    {
        var source = Suspect();
        Assert.True(ReviewCandidate(source, 4).Obstructed);
        Assert.True(ReviewCandidate(source, 5, filter: "IRCUT").Obstructed);
        var result = ReviewCandidate(source, 5, comparison: 4000);
        Assert.True(result.BrightnessConfirmed);
        Assert.True(result.MatchesSky);
        Assert.True(result.Select());
        Assert.True(ReviewCandidate(source with { Peak = .12f }, 5).Obstructed);
        source.Sky[2] = 1900;
        Assert.True(ReviewCandidate(source, 5).Obstructed);
    }

    [Fact]
    public void RegisteredDeficitAgainstBrightSkyKeepsObstructionWarning()
    {
        var source = Suspect();
        var controls = Enumerable.Range(1, 5).ToDictionary(i => Capture(i), _ => Sample(80));
        foreach (var control in controls.Values) control.Field!.Sky[1] = 2200;
        controls.Add(Capture(0), new(source, "LP"));
        var results = SeestarScreen.Review(controls.Keys, p => controls[p], CancellationToken.None);
        Assert.True(results[Capture(0)].Obstructed);
    }

    [Fact]
    public void OnlyLongNarrowTrailsGetAnIndependentSelectionRule()
    {
        var source = Suspect();
        for (int y = 0; y < 9; y++) source.Sky[y * source.Columns + 8] = 4000;
        Assert.True(ReviewCandidate(source, 0).Obstructed);
        source.Sky[9 * source.Columns + 8] = 4000;
        var result = ReviewCandidate(source, 0);
        Assert.True(result.SevereTrail);
        Assert.False(result.Obstructed);
        Assert.False(result.Select(excludeShadows: false));
        Assert.True(result.Select(excludeTrails: false));
        Assert.False((result with { RejectFolder = true }).Select(excludeTrails: false));
        source.Sky[4 * source.Columns + 9] = 4000;
        Assert.True(ReviewCandidate(source, 0).Obstructed);
    }

    [Fact]
    public void AlignedStarsNeedRepeatedDimmingAndElevatedSkyForCloudWarning()
    {
        static SeestarScreen.Exposure WithSignal(int count, float background, float signal)
        {
            var exposure = Sample(count, background);
            var stars = exposure.Field!.Stars;
            for (int i = 0; i < stars.Length; i++)
                stars[i] = stars[i] with { Signal = signal * (100 - i) };
            return exposure;
        }
        var frames = Enumerable.Range(0, 15).ToDictionary(i => Capture(i),
            i => i < 10 ? WithSignal(80, 2000, 1) : WithSignal(16, 4500, .4f));
        // Only the third nearest healthy frame aligns. The brightness
        // check must look farther for another independent comparison.
        frames[Capture(8)] = Sample(80, seed: 9);
        frames[Capture(9)] = Sample(80, seed: 17);
        frames[Capture(11)] = WithSignal(16, 4500, .95f);
        frames[Capture(12)] = WithSignal(16, 2300, .4f);
        var results = SeestarScreen.Review(frames.Keys, p => frames[p], CancellationToken.None);
        var cloudy = results[Capture(10)];
        Assert.NotNull(cloudy.CloudTransmission);
        Assert.Null(cloudy.FieldLoss);
        Assert.False(cloudy.Select());
        Assert.False(cloudy.Select(excludeLost: false));
        Assert.True(cloudy.Select(excludeClouds: false));
        Assert.False((cloudy with { RejectFolder = true }).Select(excludeClouds: false));
        Assert.True(results[Capture(11)].Select());
        Assert.True(results[Capture(12)].Select());
        frames[Capture(7)] = Sample(80, seed: 19);
        var unaligned = SeestarScreen.Review(frames.Keys, p => frames[p], CancellationToken.None);
        Assert.NotNull(unaligned[Capture(10)].FieldLoss);
        Assert.Null(unaligned[Capture(10)].CloudTransmission);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-8, false)]
    [InlineData(11, true)]
    [InlineData(15, false)]
    public void BrightRidgesAtDifferentAnglesRequireContinuousContrast(int shift, bool transpose)
    {
        var source = Suspect();
        for (int i = 0; i < 16; i++)
        {
            int x = 20 + (int)Math.Round(i * shift / 15.0);
            int y = 10 + i;
            source.Sky[transpose ? x * source.Columns + y : y * source.Columns + x] = 5000;
        }
        Assert.True(ReviewCandidate(source, 0).SevereTrail);
        Array.Fill(source.Sky, 4000f);
        Assert.False(ReviewCandidate(source, 0).SevereTrail);
    }

    [Fact]
    public void LongStarLossAcrossMidnightUsesTheHealthySessionBaseline()
    {
        var fields = Enumerable.Range(0, 103).ToDictionary(i => Capture(i),
            i => i < 60 ? Sample(80) : i == 102 ? Sample(9, 600, 19) : Sample(1));
        var results = SeestarScreen.Review(fields.Keys.Reverse(), p => fields[p], CancellationToken.None);
        Assert.Equal(43, results.Values.Count(r => !r.Select()));
        var last = results[Capture(102)];
        Assert.Equal(new StarFieldLoss(9, 80), last.FieldLoss);
        Assert.False(last.Obstructed);
        Assert.False(last.Select(excludeShadows: false));
        Assert.True(last.Select(excludeLost: false));
        Assert.False((last with { RejectFolder = true }).Select(excludeLost: false));
    }

    [Fact]
    public void SparseFramesThatStillAlignOrLackCorroborationStaySelected()
    {
        var fields = Enumerable.Range(0, 15).ToDictionary(i => Capture(i), i => i switch
        {
            1 or 2 => Sample(0),
            10 or 11 => Sample(9, 600), // Same nine stars as the controls.
            12 => Sample(9, 2000, 19), // Unmatched but no background shift.
            _ => Sample(80)
        });
        var results = SeestarScreen.Review(fields.Keys, p => fields[p], CancellationToken.None);
        Assert.All(results.Values, r => Assert.True(r.Select()));
    }

    [Fact]
    public void SeparateNightsFiltersExposuresAndTimeGapsCannotSupplyEvidence()
    {
        var fields = Enumerable.Range(0, 20).ToDictionary(i => Capture(i), _ => Sample(80));
        for (int i = 20; i < 23; i++)
        {
            fields.Add(Capture(i + 2880), Sample(0));
            fields.Add(Capture(i, "10.0s"), Sample(0));
            fields.Add(Capture(i), Sample(0, filter: "IRCUT"));
            fields.Add(Capture(i * 12), Sample(0));
        }
        var results = SeestarScreen.Review(fields.Keys, p => fields[p], CancellationToken.None);
        Assert.All(results.Values, r => Assert.True(r.Select()));
    }

    // A lane in bright nebulosity is dark relative to the ring, but is
    // still at the sky level. Shift the stars and the lane independently.
    private static SeestarScreen.Field Field(int starShift, int laneShift, bool branch = false,
        double angle = 0, bool faint = false)
    {
        const int width = 960, height = 800;
        (double sin, double cos) = Math.SinCos(angle);
        var pixels = new float[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double dx = (x - 480 - laneShift) * cos + (y - 400) * sin;
                double dy = (y - 400) * cos - (x - 480 - laneShift) * sin;
                float value = 2000 + (float)((faint ? 120 : 400) * Math.Exp(-(dx * dx + dy * dy) / 20000));
                if (Math.Abs(dx) < 20 && Math.Abs(dy) < 60) value = faint ? 1950 : 2000;
                if (branch && x < 60 && y is >= 80 and < 140) value = 1550;
                pixels[y * width + x] = value;
            }
        var random = new Random(702);
        for (int i = 0; i < 30; i++)
        {
            int dx = random.Next(160, width - 160) - 480;
            int dy = random.Next(80, height - 80) - 400;
            int x = 480 + starShift + (int)Math.Round(dx * cos - dy * sin);
            int y = 400 + (int)Math.Round(dx * sin + dy * cos);
            pixels[y * width + x] += 50000 - i * 1000;
        }
        return SeestarScreen.Measure(pixels, width, height);
    }

    [Fact]
    public void AddingSecondSkyMatchClearsEarlierWarningJustLikeOneImport()
    {
        var lights = new Dictionary<string, SeestarScreen.Exposure>
        {
            ["sky/a.fit"] = new(Field(-80, -80), "LP"),
            ["sky/b.fit"] = new(Field(0, 0), "LP"),
            ["sky/c.fit"] = new(Field(100, 100), "LP"),
        };
        Dictionary<string, SeestarLight> Review(IEnumerable<string> paths) =>
            SeestarScreen.Review(paths, path => lights[path], CancellationToken.None);
        var first = Review(["sky/a.fit", "sky/b.fit"]);
        Assert.False(first["sky/b.fit"].Select());
        var updated = Review(SeestarScreen.ReviewPaths(["sky/c.fit"], first.Keys));
        Assert.True(updated["sky/b.fit"].Select());
        foreach (var (path, light) in Review(lights.Keys))
            Assert.Equal(light, updated[path]);
    }

    [Fact]
    public void RegisteredSkyNeedsTwoIndependentMatchesAndCannotOverrideRejectFolder()
    {
        var fields = new Dictionary<string, SeestarScreen.Exposure>
        {
            ["reject/a.fit"] = new(Field(-80, -80), "LP"),
            ["reject/b.fit"] = new(Field(0, 0), "LP"),
            ["reject/c.fit"] = new(Field(100, 100), "LP"),
        };
        SeestarLight Check() => SeestarScreen.Review(fields.Keys.Reverse(), path => fields[path],
            CancellationToken.None)["reject/b.fit"];
        var result = Check();
        Assert.True(result.Shadow >= .04);
        Assert.True(result.MatchesSky);
        Assert.False(result.Select());
        Assert.True(result.Select(includeReject: true));
        fields["reject/c.fit"] = fields["reject/c.fit"] with { Filter = "IRCut" };
        Assert.True(Check().Obstructed);
    }

    [Fact]
    public void FieldRotationAndTranslationPreserveTheSkyMatch()
    {
        var source = Field(0, 0);
        Assert.True(source.Peak >= SeestarScreen.Threshold);
        Assert.True(SeestarScreen.MatchesSky(source,
            [Field(-80, -80, angle: .12), Field(100, 100, angle: -.08)], CancellationToken.None));
    }

    [Fact]
    public void MatchingFaintShadowsWithoutBrightSurroundStayFlagged()
    {
        static SeestarScreen.Field Faint(int shift) => Field(shift, shift, faint: true);
        var source = Faint(0);
        Assert.True(source.Peak >= SeestarScreen.Threshold);
        Assert.False(SeestarScreen.MatchesSky(source, [Faint(-80), Faint(100)], CancellationToken.None));
    }

    [Fact]
    public void MovingForegroundOrMissingStarsKeepTheWarning()
    {
        var source = Field(0, 0);
        var left = Field(-80, -80);
        var right = Field(100, 100);
        Assert.False(SeestarScreen.MatchesSky(source, [source, source], CancellationToken.None));
        Assert.False(SeestarScreen.MatchesSky(source, [left, Field(100, 0)], CancellationToken.None));
        Assert.False(SeestarScreen.MatchesSky(source, [left, right with { Stars = [] }], CancellationToken.None));
        Assert.False(SeestarScreen.MatchesSky(Field(0, 0, branch: true), [left, right], CancellationToken.None));
    }
}
