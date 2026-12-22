using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Seiza.App.Interop;

namespace Seiza.App.Services;

internal sealed record SeestarLight(bool RejectFolder, double? Shadow, bool MatchesSky = false)
{
    public StarFieldLoss? FieldLoss { get; init; }
    public bool SevereTrail { get; init; }
    public float? CloudTransmission { get; init; }
    public bool BrightnessConfirmed { get; init; }
    public bool PersistentEdge { get; init; }
    public bool ConnectedShadow { get; init; }
    public bool GapShadow { get; init; }
    public bool MovingShadow { get; init; }
    public bool MultiscaleShadow { get; init; }
    public bool EdgeShadow { get; init; }
    public bool CurveShadow { get; init; }
    public SeestarScreen.BranchCurve? RegisteredShadow { get; init; }
    public bool Obstructed => (Shadow >= SeestarScreen.Threshold || ConnectedShadow ||
        GapShadow || MovingShadow || MultiscaleShadow || EdgeShadow || CurveShadow || RegisteredShadow != null) &&
        !MatchesSky && !SevereTrail && !PersistentEdge;
    public bool Select(bool includeReject = false, bool excludeShadows = true, bool excludeLost = true,
        bool excludeTrails = true, bool excludeClouds = true) =>
        (includeReject || !RejectFolder) && (!excludeShadows || !Obstructed) &&
        (!excludeLost || FieldLoss is null) && (!excludeTrails || !SevereTrail) &&
        (!excludeClouds || CloudTransmission is null);
}

internal sealed record StarFieldLoss(int Candidates, int Typical);

internal static partial class SeestarScreen
{
    internal const double Threshold = .04;
    private const int Radius = 20;
    private const int MinimumStars = 8;

    internal static bool IsRejectFolder(string path) =>
        string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "reject", StringComparison.OrdinalIgnoreCase);

    // Review compares lights within a folder, including renamed files
    // without a session key. Adding a light invalidates that folder only.
    internal static string[] ReviewPaths(IReadOnlyList<string> added, IEnumerable<string> previous)
    {
        var folders = added.Select(Path.GetDirectoryName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return added.Concat(previous.Where(p => folders.Contains(Path.GetDirectoryName(p))))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static Task<Dictionary<string, SeestarLight>> InspectAsync(
        IReadOnlyList<string> paths, IProgress<int>? progress, CancellationToken token) => Task.Run(() =>
    {
        int index = 0;
        return Review(paths, path =>
        {
            index++;
            var header = ImageSourceService.TryReadHeader(path);
            if (header?.Text("CREATOR")?.Contains("Seestar", StringComparison.OrdinalIgnoreCase) != true &&
                header?.Text("INSTRUME")?.Contains("Seestar", StringComparison.OrdinalIgnoreCase) != true) return null;
            progress?.Report(index);
            var field = header.Headers.TryGetValue("BITPIX", out var bits) && bits.ToString() == "16"
                ? Measure(path) : null;
            return new Exposure(field, header.Text("FILTER"));
        }, token);
    }, token);

    internal sealed record Exposure(Field? Field, string? Filter);

    // Seestar names sort by target, exposure, filter and capture time. Keep a
    // bounded window per folder without changing the user's stack order.
    internal static Dictionary<string, SeestarLight> Review(IEnumerable<string> paths,
        Func<string, Exposure?> read, CancellationToken token)
    {
        var result = new Dictionary<string, SeestarLight>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in paths.Distinct(StringComparer.OrdinalIgnoreCase)
            .GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
        {
            var window = new List<(string Path, Exposure Light)>();
            var samples = new List<SessionSample>();
            // Delay confirmation until the surrounding frames have each
            // been compared with their own reference sky.
            var registered = new List<RegisteredFrame>();
            var confirmed = new Dictionary<string, BranchCurve>();
            int pending = 0;
            void ConfirmNext()
            {
                var frame = registered[pending++];
                if (ConfirmRegistered(frame, registered))
                    confirmed.Add(frame.Sample.Path, frame.Curve!);
                if (pending > Radius) { registered.RemoveAt(0); pending--; }
            }
            void Decide(int at)
            {
                var (path, light) = window[at];
                token.ThrowIfCancellationRequested();
                var decision = new SeestarLight(IsRejectFolder(path), light.Field?.Peak);
                if (light.Field is Field field && decision.Obstructed)
                {
                    var neighbors = window.Where((item, i) => i != at &&
                        string.Equals(item.Light.Filter, light.Filter, StringComparison.OrdinalIgnoreCase))
                        .Select(item => item.Light.Field).OfType<Field>();
                    if (MatchesSky(field, neighbors, token))
                        decision = decision with { MatchesSky = true };
                    else if (field.Stars.Length >= 4 * MinimumStars)
                    {
                        float background = field.Background;
                        if (HasSevereTrail(field, background))
                            decision = decision with { SevereTrail = true };
                        else if (MatchesBrightness(field, background, neighbors, token))
                            decision = decision with { MatchesSky = true, BrightnessConfirmed = true };
                        else if (IsPersistentEdge(field, path, light.Filter, window, token))
                            decision = decision with { PersistentEdge = true };
                    }
                }
                // The connected-region fallback has its own contrast test.
                // Preserve existing sky matches and fixed edge exemptions.
                if (light.Field?.ConnectedShadow == true)
                    decision = decision with { ConnectedShadow = true };
                // An actual dark obstruction takes priority over a bright
                // line along its edge. Thin trails need no shadow trigger.
                if (!decision.Obstructed && light.Field?.ThinTrail == true)
                    decision = decision with { SevereTrail = true };
                if (light.Field is { Shadows: { } shadows } && decision.Shadow < Threshold &&
                    !decision.ConnectedShadow && !decision.SevereTrail)
                {
                    if (shadows.Branch)
                        decision = decision with { GapShadow = true };
                    else if (shadows.Points.Length >= 10 && HasMovingShadow(window, at))
                        decision = decision with { MovingShadow = true };
                    else if (shadows.Broad)
                        decision = decision with { MultiscaleShadow = true };
                }
                if (light.Field is Field measured && SessionSample.Create(path, light.Filter, measured) is { } sample)
                {
                    samples.Add(sample);
                    bool candidate = decision.Select(true) && !decision.MatchesSky && !decision.PersistentEdge;
                    var frame = MeasureRegistered(sample, measured, window, candidate, token);
                    if (candidate && measured.Shadows is { } evidence)
                    {
                        if (HasEdgeShadow(window, at, frame))
                            decision = decision with { EdgeShadow = true };
                        else if (evidence.Curve is { } curve && ConfirmCurve(window, at, curve))
                            decision = decision with { CurveShadow = true };
                    }
                    if (frame != null)
                    {
                        registered.Add(frame);
                        if (registered.Count > pending + Radius) ConfirmNext();
                    }
                }
                result.Add(path, decision);
            }
            int next = 0;
            foreach (string path in folder.Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (read(path) is not Exposure light) continue;
                window.Add((path, light));
                if (window.Count <= next + Radius) continue;
                Decide(next++);
                if (next > Radius) { window.RemoveAt(0); next--; }
            }
            while (next < window.Count) Decide(next++);
            foreach (var session in samples.GroupBy(s => s.Key))
                CheckFieldLoss(session.OrderBy(s => s.Time).ToArray(), result, token);
            while (pending < registered.Count) ConfirmNext();
            foreach (var (path, curve) in confirmed)
                if (result[path].Select(true)) result[path] = result[path] with { RegisteredShadow = curve };
        }
        return result;
    }

    // Seestar's filename prefix identifies the target, exposure and filter.
    // Use a noon boundary so a capture run can cross midnight. Renamed files
    // with no reliable grouping retain the original spatial check alone.
    [GeneratedRegex(@"^(Light_.+_)(\d{8}-\d{6})(?:_\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CaptureName();

    private sealed record SessionKey(string Prefix, string? Filter, DateOnly Night, int Width, int Height, int Tile);
    private sealed record SessionSample(SessionKey Key, string Path, DateTime Time, Star[] Stars, float Background)
    {
        public static SessionSample? Create(string path, string? filter, Field field)
        {
            Match match = CaptureName().Match(System.IO.Path.GetFileNameWithoutExtension(path));
            if (!match.Success || !DateTime.TryParseExact(match.Groups[2].Value, "yyyyMMdd-HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) || time.Year < 2) return null;
            var key = new SessionKey(match.Groups[1].Value.ToUpperInvariant(), filter?.ToUpperInvariant(),
                DateOnly.FromDateTime(time.AddHours(-12)), field.Columns, field.Rows, field.Tile);
            // Retain only a scalar and the small star list after the sky grid leaves the window.
            return new(key, path, time, field.Stars, field.Background);
        }
    }

    private static void CheckFieldLoss(SessionSample[] frames, Dictionary<string, SeestarLight> result,
        CancellationToken token)
    {
        if (frames.Length < 8) return;
        int typical = frames.Select(f => f.Stars.Length).Order().ElementAt((frames.Length - 1) / 2);
        if (typical < 4 * MinimumStars) return;
        float sky = frames.Select(f => f.Background).Order().ElementAt(frames.Length / 2);
        if (sky <= 0) return;

        // Use a session baseline so a long stretch behind trees cannot
        // become its own reference. Require two nearby weak exposures too.
        bool Weak(SessionSample sample) => sample.Stars.Length <= typical / 4;
        for (int i = 0; i < frames.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var frame = frames[i];
            var light = result[frame.Path];
            if (!Weak(frame) || light.Obstructed || light.MatchesSky || light.SevereTrail) continue;
            bool shifted = frame.Background <= sky / 2 || frame.Background >= sky * 2;
            if (!shifted && frame.Stars.Length >= MinimumStars) continue;
            int support = 0;
            for (int j = Math.Max(0, i - 2); j <= Math.Min(frames.Length - 1, i + 2); j++)
            {
                if (i != j && Weak(frames[j]) && (frames[j].Time - frame.Time).Duration() <= TimeSpan.FromMinutes(5))
                    support++;
            }
            if (support < 2) continue;
            bool aligned = false;
            var transmission = new List<float>();
            if (frame.Stars.Length >= MinimumStars)
            {
                // A few bright stars can still register through heavy haze.
                // Compare those same stars with well-populated exposures.
                var controls = frames.Where(f => f.Stars.Length >= typical)
                    .OrderBy(f => (f.Time - frame.Time).Duration()).Take(10);
                int attempts = 0;
                foreach (var control in controls)
                {
                    // Keep the original three-frame field-loss decision. Once
                    // aligned, look farther for three usable flux comparisons.
                    if (attempts++ >= 3 && (!aligned || frame.Background < 2 * sky)) break;
                    token.ThrowIfCancellationRequested();
                    if (Register(frame.Stars, control.Stars) is not Transform map) continue;
                    aligned = true;
                    if (frame.Background >= 2 * sky && control.Background < 1.5 * sky &&
                        RelativeSignal(frame.Stars, control.Stars, map) is float ratio)
                        transmission.Add(ratio);
                    if (transmission.Count == 3) break;
                }
            }
            if (!aligned)
                result[frame.Path] = light with { FieldLoss = new(frame.Stars.Length, typical) };
            else if (transmission.Count >= 2)
            {
                transmission.Sort();
                float ratio = transmission[transmission.Count / 2];
                if (ratio <= .6f) result[frame.Path] = light with { CloudTransmission = ratio };
            }
        }
    }

    [LibraryImport("seiza_cabi", EntryPoint = "seiza_read_image", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Read(string path, long plane, float scale, out nint error);
    [LibraryImport("seiza_cabi", EntryPoint = "seiza_image_file_info")]
    private static partial ImageSize Info(nint image);
    [LibraryImport("seiza_cabi", EntryPoint = "seiza_image_file_samples")]
    private static unsafe partial float* Samples(nint image, out nuint length);
    [LibraryImport("seiza_cabi", EntryPoint = "seiza_image_file_free")]
    private static partial void Free(nint image);

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageSize { public nuint Width, Height, Channels; }

    internal sealed record Field(int Columns, int Rows, int Tile, float[] Sky, float[] Drops, float Peak, Star[] Stars)
    {
        public bool ThinTrail { get; init; }
        public bool ConnectedShadow { get; init; }
        public float[] Normalized { get; init; } = [];
        public ShadowMap? Shadows { get; init; }
        private float? _background;
        public float Background => _background ??= Sky.Order().ElementAt(Sky.Length / 2);
    }
    internal readonly record struct Star(float X, float Y, float Signal = 0);

    // A bright nebula can raise the comparison ring around ordinary sky.
    // Only clear that warning when the surrounding structure follows the
    // stars in two independent exposures. A real deficit below the frame's
    // background, or any unexplained patch, keeps the original warning.
    internal static bool MatchesSky(Field field, IEnumerable<Field> neighbors, CancellationToken token)
    {
        if (field.Stars.Length < MinimumStars) return false;
        float background = field.Background;
        var patches = new List<Star>();
        int w = field.Columns;
        for (int y = 1; y < field.Rows - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int count = 0;
                for (int j = y - 1; j <= y + 1; j++)
                    for (int i = x - 1; i <= x + 1; i++)
                        if (field.Drops[j * w + i] >= Threshold) count++;
                if (count < 3) continue;
                if (field.Sky[y * w + x] < background * (1 - Threshold)) return false;
                if (!HasBrightSurround(field, x, y, background)) return false;
                patches.Add(new(x, y));
            }
        if (patches.Count == 0) return false;
        var votes = new (int Count, bool Moved)[patches.Count];
        int remaining = patches.Count;
        foreach (var other in neighbors)
        {
            token.ThrowIfCancellationRequested();
            if (other.Columns != w || other.Rows != field.Rows || other.Tile != field.Tile ||
                other.Stars.Length < MinimumStars || Register(field.Stars, other.Stars) is not Transform map) continue;
            for (int i = 0; i < patches.Count; i++)
            {
                ref var vote = ref votes[i];
                if (vote.Count >= 2 && vote.Moved) continue;
                Star center = patches[i];
                if (!SamePatch(field, other, center, map)) continue;
                // Identical pointings cannot distinguish a stationary foreground
                // from a sky feature. Require a displacement beyond the
                // center tile and its immediate neighbors.
                Star mapped = map.Apply(center);
                float dx = mapped.X - center.X, dy = mapped.Y - center.Y;
                vote.Moved |= dx * dx + dy * dy >= 4;
                if (++vote.Count >= 2 && vote.Moved && --remaining == 0) return true;
            }
        }
        return false;
    }

    // Only excuse a single marginal three-tile notch on the outermost row
    // or column. A second suspect area, corner or wider shadow vetoes it.
    private static bool IsPersistentEdge(Field field, string path, string? filter,
        List<(string Path, Exposure Light)> window, CancellationToken token)
    {
        Span<int> dark = stackalloc int[3];
        int count = 0, w = field.Columns, h = field.Rows;
        for (int i = 0; i < field.Drops.Length; i++)
        {
            if (field.Drops[i] < Threshold) continue;
            if (count == dark.Length || field.Drops[i] > .06f) return false;
            dark[count++] = i;
        }
        if (count != 3) return false;
        int center = dark[1], x = center % w, y = center / w;
        bool vertical = x == 0 || x == w - 1;
        if (!vertical && y != 0 && y != h - 1) return false;
        int along = vertical ? w : 1;
        int inward = vertical ? (x == 0 ? 1 : -1) : (y == 0 ? w : -w);
        if (dark[0] != center - along || dark[2] != center + along ||
            (vertical ? y : x) < 2 || (vertical ? h - y : w - x) <= 2 ||
            (vertical ? w : h) < 5) return false;

        // Compare with the adjacent strip, even when noise pushes a
        // neighboring exposure below the original detection threshold.
        bool SameNotch(Field other)
        {
            Span<float> strip = stackalloc float[20];
            int n = 0;
            for (int i = -2; i <= 2; i++)
                for (int j = 1; j <= 4; j++)
                    strip[n++] = other.Sky[center + i * along + j * inward];
            strip.Sort();
            float level = strip[10];
            if (level <= 0 || strip[0] < .96f * level) return false;
            for (int i = -2; i <= 2; i++)
            {
                float deficit = 1 - other.Sky[center + i * along] / level;
                if (Math.Abs(i) == 2 && deficit > .02f) return false;
                if (Math.Abs(i) == 1 && deficit < .01f) return false;
                if (i == 0 && deficit < .03f) return false;
                if (deficit > .08f) return false;
            }
            return true;
        }

        if (!SameNotch(field) || SessionSample.Create(path, filter, field) is not { } source) return false;
        int before = 0, after = 0;
        var times = new HashSet<DateTime>();
        var positions = new List<Star> { new(x, y) };
        bool moved = false;
        foreach (var item in window)
        {
            token.ThrowIfCancellationRequested();
            if (item.Path == path || item.Light.Field is not Field other ||
                SessionSample.Create(item.Path, item.Light.Filter, other) is not { } sample ||
                sample.Key != source.Key || sample.Time == source.Time ||
                (sample.Time - source.Time).Duration() > TimeSpan.FromMinutes(5) || !times.Add(sample.Time)) continue;
            if (!SameNotch(other) || other.Stars.Length < MinimumStars ||
                Register(field.Stars, other.Stars) is not Transform map) continue;
            if (sample.Time < source.Time) before++;
            else after++;
            var point = map.Apply(new(x, y));
            foreach (var prior in positions)
            {
                float dx = point.X - prior.X, dy = point.Y - prior.Y;
                if (dx * dx + dy * dy >= 4) moved = true;
            }
            positions.Add(point);
        }
        int matches = before + after;
        return moved && before >= 2 && after >= 2 && matches >= 6 && matches * 4 >= times.Count * 3;
    }

    // A narrow bright track can raise the comparison ring on either side.
    // Keep the thin vertical test and also follow wider tracks at any angle.
    private static bool HasSevereTrail(Field field, float background)
    {
        if (background <= 0) return false;
        int w = field.Columns;
        var sky = field.Sky;
        for (int x = 1; x < w - 1; x++)
        {
            int run = 0;
            for (int p = x; p < sky.Length; p += w)
            {
                if (sky[p] >= 1.5 * background && sky[p] > 1.2 * Math.Max(sky[p - 1], sky[p + 1]))
                {
                    if (++run >= 10) return true;
                }
                else run = 0;
            }
        }
        return HasLinearRidge(field, background, false) || HasLinearRidge(field, background, true);
    }

    // Step along the longer projection of the line. Endpoints define
    // slopes from -1 to +1. Require a bright ridge with dark flanks along
    // its full length so broad gradients and isolated stars cannot qualify.
    private static bool HasLinearRidge(Field field, float background, bool transpose)
    {
        const int length = 16, flank = 3;
        int width = transpose ? field.Rows : field.Columns;
        int height = transpose ? field.Columns : field.Rows;
        int across = transpose ? field.Columns : 1;
        int along = transpose ? 1 : field.Columns;
        bool Ridge(int x, int y)
        {
            int p = x * across + y * along;
            var sky = field.Sky;
            return sky[p] >= 1.5f * background &&
                sky[p] > 1.3f * Math.Max(sky[p - flank * across], sky[p + flank * across]);
        }
        for (int y = 0; y <= height - length; y++)
            for (int x = flank; x < width - flank; x++)
            {
                if (!Ridge(x, y)) continue;
                for (int dx = 1 - length; dx < length; dx++)
                {
                    if (x + dx < flank || x + dx >= width - flank || !Ridge(x + dx, y + length - 1)) continue;
                    int i = 1;
                    while (i < length - 1 && Ridge(x + (int)Math.Round((double)dx * i / (length - 1)), y + i)) i++;
                    if (i == length - 1) return true;
                }
            }
        return false;
    }

    // At a mosaic edge a whole correlation patch may not overlap. Check
    // each contributing tile instead, normalized for changes in sky level.
    private static bool MatchesBrightness(Field field, float background, IEnumerable<Field> neighbors,
        CancellationToken token)
    {
        if (background <= 0 || field.Peak >= .10) return false;
        int w = field.Columns, h = field.Rows;
        var tiles = new HashSet<int>();
        Span<int> patch = stackalloc int[9];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int count = 0;
                for (int j = y - 1; j <= y + 1; j++)
                    for (int i = x - 1; i <= x + 1; i++)
                        if (field.Drops[j * w + i] >= Threshold) patch[count++] = j * w + i;
                if (count < 3) continue;
                foreach (int id in patch[..count])
                {
                    if (field.Sky[id] < .98 * background) return false;
                    tiles.Add(id);
                }
            }
        if (tiles.Count == 0) return false;
        var references = new List<(Field Field, Transform Map)>();
        foreach (var other in neighbors)
        {
            token.ThrowIfCancellationRequested();
            if (other.Columns == w && other.Rows == h && other.Tile == field.Tile &&
                other.Stars.Length >= MinimumStars && Register(field.Stars, other.Stars) is Transform map &&
                other.Background > 0) references.Add((other, map));
        }
        if (references.Count < 5) return false;
        Span<float> values = stackalloc float[2 * Radius];
        foreach (int id in tiles)
        {
            int count = 0;
            var center = new Star(id % w, id / w);
            foreach (var (other, map) in references)
            {
                var p = map.Apply(center);
                int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
                if (x < 0 || x >= w || y < 0 || y >= h) continue;
                values[count++] = other.Sky[y * w + x] / other.Background;
            }
            if (count < 5) return false;
            values[..count].Sort();
            if (field.Sky[id] / background < (1 - Threshold) * values[count / 2]) return false;
        }
        return true;
    }

    // Slow-moving branches can correlate between neighboring exposures.
    // Only consider a sky match when multiple tiles within two ring radii
    // rise above the background by twice the warning contrast.
    private static bool HasBrightSurround(Field field, int x, int y, float background)
    {
        int bright = 0;
        for (int j = Math.Max(0, y - 10); j <= Math.Min(field.Rows - 1, y + 10); j++)
            for (int i = Math.Max(0, x - 10); i <= Math.Min(field.Columns - 1, x + 10); i++)
                if (field.Sky[j * field.Columns + i] >= background * (1 + 2 * Threshold) && ++bright >= 2)
                    return true;
        return false;
    }

    private readonly record struct Transform(float A, float B, float X, float Y)
    {
        public Star Apply(Star p) => new(A * p.X - B * p.Y + X, B * p.X + A * p.Y + Y);
    }

    // The signal is the background-subtracted flux already used to rank
    // peaks. Match one-to-one within the registration tolerance.
    private static float? RelativeSignal(Star[] source, Star[] target, Transform map)
    {
        Span<float> ratios = stackalloc float[source.Length];
        UInt128 used = 0;
        int n = 0;
        foreach (var star in source)
        {
            if (star.Signal <= 0) continue;
            var p = map.Apply(star);
            for (int i = 0; i < target.Length; i++)
            {
                var q = target[i];
                float dx = p.X - q.X, dy = p.Y - q.Y;
                UInt128 bit = UInt128.One << i;
                if (q.Signal <= 0 || (used & bit) != 0 || dx * dx + dy * dy > .15f * .15f) continue;
                used |= bit;
                ratios[n++] = star.Signal / q.Signal;
                break;
            }
        }
        if (n < MinimumStars) return null;
        ratios[..n].Sort();
        return ratios[n / 2];
    }

    // Same instrument, nearby captures: try long baselines of similar
    // length among the brightest stars, then verify against the wider field.
    private static Transform? Register(Star[] source, Star[] target)
    {
        int n = Math.Min(24, source.Length), m = Math.Min(24, target.Length);
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                float dx = source[j].X - source[i].X, dy = source[j].Y - source[i].Y;
                float squared = dx * dx + dy * dy;
                if (squared < 225) continue;
                for (int k = 0; k < m; k++)
                    for (int l = 0; l < m; l++)
                    {
                        float u = target[l].X - target[k].X, v = target[l].Y - target[k].Y;
                        if (Math.Abs(u * u + v * v - squared) > squared * .012f) continue;
                        float a = (dx * u + dy * v) / squared, b = (dx * v - dy * u) / squared;
                        if (a < .96f) continue;
                        var map = new Transform(a, b, target[k].X - a * source[i].X + b * source[i].Y,
                            target[k].Y - b * source[i].X - a * source[i].Y);
                        int matches = 0;
                        UInt128 used = 0;
                        foreach (Star star in source)
                        {
                            Star p = map.Apply(star);
                            for (int index = 0; index < target.Length; index++)
                            {
                                Star q = target[index];
                                float ex = p.X - q.X, ey = p.Y - q.Y;
                                if (ex * ex + ey * ey > .15f * .15f) continue;
                                UInt128 bit = UInt128.One << index;
                                if ((used & bit) != 0) continue;
                                used |= bit;
                                if (++matches >= MinimumStars) return map;
                                break;
                            }
                        }
                    }
            }
        return null;
    }

    // Pearson correlation after resampling the neighboring sky grid.
    // Offset and throughput differences should not change the verdict.
    private static bool SamePatch(Field source, Field target, Star center, Transform map)
    {
        int w = source.Columns, h = source.Rows;
        Star mapped = map.Apply(center);
        if (mapped.X < -.5f || mapped.X >= w - .5f || mapped.Y < -.5f || mapped.Y >= h - .5f) return false;
        double sx = 0, sy = 0, xx = 0, yy = 0, xy = 0;
        int n = 0;
        for (int y = Math.Max(0, (int)center.Y - 6); y <= Math.Min(h - 1, center.Y + 6); y++)
            for (int x = Math.Max(0, (int)center.X - 6); x <= Math.Min(w - 1, center.X + 6); x++)
            {
                Star p = map.Apply(new(x, y));
                if (p.X < 0 || p.Y < 0 || p.X >= w - 1 || p.Y >= h - 1) continue;
                int i = (int)p.Y * w + (int)p.X;
                float fx = p.X - (int)p.X, fy = p.Y - (int)p.Y;
                float[] s = target.Sky;
                double a = source.Sky[y * w + x];
                double b = float.Lerp(float.Lerp(s[i], s[i + 1], fx), float.Lerp(s[i + w], s[i + w + 1], fx), fy);
                sx += a; sy += b; xx += a * a; yy += b * b; xy += a * b;
                n++;
            }
        if (n < 36) return false;
        double vx = xx - sx * sx / n, vy = yy - sy * sy / n;
        return vx > 0 && vy > 0 && xy - sx * sy / n >= .8 * Math.Sqrt(vx * vy);
    }

    internal static unsafe Field? Measure(string path)
    {
        nint image = Read(path, -1, 0, out nint error);
        if (error != 0) NativeMethods.FreeString(error);
        if (image == 0) return null;
        try
        {
            ImageSize size = Info(image);
            if (size.Channels != 1 || size.Width is < 480 or > 8192 || size.Height is < 480 or > 8192) return null;
            float* data = Samples(image, out nuint length);
            if (data == null || length != size.Width * size.Height) return null;
            return Measure(new ReadOnlySpan<float>(data, (int)length), (int)size.Width, (int)size.Height);
        }
        finally { Free(image); }
    }

    // Median of 25 Bayer quads per tile suppresses isolated stars and hot pixels.
    // Match the sampling scale to the short side of the sensor.
    internal static Field Measure(ReadOnlySpan<float> pixels, int width, int height)
    {
        int step = Math.Min(width, height) >= 2000 ? 8 : 4;
        int tile = 5 * step, cols = width / tile, rows = height / tile;
        var sky = new float[rows * cols];
        Span<float> samples = stackalloc float[25];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                for (int i = 0; i < 25; i++)
                {
                    int p = (y * tile + i / 5 * step + step / 2 - 1) * width + x * tile + i % 5 * step + step / 2 - 1;
                    samples[i] = (pixels[p] + pixels[p + 1] + pixels[p + width] + pixels[p + width + 1]) / 4;
                }
                samples.Sort();
                sky[y * cols + x] = samples[12];
            }

        var bins = BinPixels(pixels, width, height, step);
        return Analyze(sky, cols, rows, tile, bins, width / step, height / step);
    }

    internal static Field Analyze(float[] sky, int cols, int rows, int tile, float[] bins, int w, int h)
    {
        Span<float> samples = stackalloc float[25];
        var faint = new float[sky.Length];
        // Compare against a ring five tiles away, including partial rings at
        // the frame edge. Keep the original high-confidence detections.
        var drops = new float[sky.Length];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                int n = 0;
                for (int j = y - 5; j <= y + 5; j += 5)
                    for (int i = x - 5; i <= x + 5; i += 5)
                        if (i >= 0 && i < cols && j >= 0 && j < rows && (i != x || j != y))
                            samples[n++] = sky[j * cols + i];
                samples[..n].Sort();
                float local = (samples[n / 2] + samples[(n - 1) / 2]) / 2;
                int index = y * cols + x;
                float drop = local - sky[index];
                if (local > 0 && drop >= 64) drops[index] = drop / local;
                if (local > 0 && drop >= Threshold * local) faint[index] = drop;
            }

        // Strongest deficit shared by at least three tiles in a 3x3 patch.
        float peak = 0;
        for (int y = 1; y < rows - 1; y++)
            for (int x = 1; x < cols - 1; x++)
            {
                for (int j = 0; j < 3; j++)
                    drops.AsSpan((y + j - 1) * cols + x - 1, 3).CopyTo(samples[(j * 3)..]);
                samples[..9].Sort();
                peak = Math.Max(peak, samples[6]);
            }
        if (peak < Threshold)
            peak = Math.Max(peak, AdaptiveShadow(sky, cols, rows, drops, faint));
        var stars = FindStars(bins, w, h, tile / 5);
        var shadows = MeasureShadows(bins, w, h);
        var field = new Field(cols, rows, tile, sky, drops, peak, stars)
        {
            ThinTrail = HasThinTrail(bins, w, h),
            ConnectedShadow = peak < Threshold && shadows?.Connected == true,
            Shadows = shadows
        };
        return field with { Normalized = NormalizedSky(bins, w, h, field) };
    }

    // Adjacent tile differences cancel a slowly changing background. For
    // Gaussian noise median(|a-b|) is 0.954 times the single-tile sigma.
    // Below the usual 64-count floor require an extended deficit instead
    // of trusting a few noisy tiles or a bright comparison ring.
    private static float AdaptiveShadow(float[] sky, int w, int h, float[] drops, float[] faint)
    {
        if (w < 5 || h < 5) return 0;
        float background = sky.Order().ElementAt(sky.Length / 2);
        if (background <= 0 || background >= 64 / Threshold) return 0;
        var differences = new float[2 * (w - 1) * (h - 1)];
        int n = 0;
        for (int y = 1; y < h; y++)
            for (int x = 1; x < w; x++)
            {
                int p = y * w + x;
                differences[n++] = Math.Abs(sky[p] - sky[p - 1]);
                differences[n++] = Math.Abs(sky[p] - sky[p - w]);
            }
        float sigma = Math.Max(1, differences.Order().ElementAt(n / 2) * 1.048f);
        if (2.5f * sigma >= 64) return 0;
        for (int p = 0; p < faint.Length; p++)
        {
            float delta = faint[p];
            faint[p] = delta >= 2.5f * sigma && sky[p] <= background - 2 * sigma
                ? delta / (sky[p] + delta) : 0;
        }

        float peak = 0;
        Span<float> patch = stackalloc float[9];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int p = y * w + x;
                if (faint[p] == 0) continue;
                int count = 0;
                for (int j = -1; j <= 1; j++)
                    for (int i = -1; i <= 1; i++)
                        if (faint[p + j * w + i] > 0) patch[count++] = faint[p + j * w + i];
                if (count < 6) continue;
                patch[..count].Sort();
                peak = Math.Max(peak, patch[count - 3]);
                for (int j = -1; j <= 1; j++)
                    for (int i = -1; i <= 1; i++)
                    {
                        int q = p + j * w + i;
                        drops[q] = Math.Max(drops[q], faint[q]);
                    }
            }
        return peak;
    }

    // Thin tracks can disappear in a median sky tile. Vote for lines in
    // the finer star image, then check continuity along the strongest line.
    private static bool HasThinTrail(float[] bins, int w, int h)
    {
        if (Math.Min(w, h) < 60) return false;
        var signal = new float[bins.Length];
        var columns = new float[w];
        for (int y = 0; y < h; y++)
        {
            float sum = 0;
            for (int x = 0; x < w; x++)
            {
                columns[x] += bins[y * w + x];
                if (y >= 9) columns[x] -= bins[(y - 9) * w + x];
                sum += columns[x];
                if (x >= 9) sum -= columns[x - 9];
                if (x < 8 || y < 8) continue;
                int p = (y - 4) * w + x - 4;
                float smooth = 9 * bins[p] + 3 * (bins[p - 1] + bins[p + 1] + bins[p - w] + bins[p + w])
                    + bins[p - w - 1] + bins[p - w + 1] + bins[p + w - 1] + bins[p + w + 1];
                signal[p] = smooth / 25 - sum / 81;
            }
        }

        // Estimate the noise and bright tail from a subsample. Cap the
        // number of voters for unusually large sensors and flat images.
        var sample = new float[signal.Length / 7];
        for (int i = 0; i < sample.Length; i++) sample[i] = signal[i * 7];
        Array.Sort(sample);
        float median = sample[sample.Length / 2];
        float cutoff = sample[sample.Length - Math.Min(257, sample.Length / 50)];
        if (cutoff <= 0) return false;
        for (int i = 0; i < sample.Length; i++) sample[i] = Math.Abs(sample[i] - median);
        float sigma = sample.Order().ElementAt(sample.Length / 2) * 1.483f;
        var points = new List<Star>(2000);
        for (int p = 0; p < signal.Length; p++)
            if (signal[p] >= cutoff)
            {
                points.Add(new(p % w, p / w));
                if (points.Count > 3500) return false;
            }
        if (points.Count < 75) return false;

        int offset = w + 1, best = 0;
        var votes = new int[2 * w + h + 4];
        float cos = 0, sin = 0, distance = 0;
        for (int angle = 0; angle < 546; angle++)
        {
            var (s, c) = MathF.SinCos(angle * MathF.PI / 546);
            Array.Clear(votes);
            foreach (var point in points)
            {
                int d = (int)MathF.Round(point.X * c + point.Y * s) + offset;
                votes[d]++;
            }
            for (int i = 0; i < votes.Length - 1; i++)
            {
                int count = votes[i] + votes[i + 1];
                if (count <= best) continue;
                best = count;
                cos = c;
                sin = s;
                distance = i - offset + .5f;
            }
        }
        if (best < 75) return false;
        // Dense star clusters can win the vote but have gaps between
        // stars. Require a sustained run of locally bright samples.
        const int length = 60;
        Span<(int Hit, float Left, float Right)> recent = stackalloc (int, float, float)[length];
        recent.Clear();
        int occupied = 0;
        float left = 0, right = 0;
        int flankX = (int)MathF.Round(6 * cos), flankY = (int)MathF.Round(6 * sin);
        int flank = flankY * w + flankX;
        for (int i = 0; i <= 2 * (w + h); i++)
        {
            int t = i - w - h;
            int hit = 0;
            float a = 0, b = 0;
            for (int j = -1; j <= 1; j++)
            {
                float r = distance + j * .75f;
                int x = (int)MathF.Round(r * cos - t * sin);
                int y = (int)MathF.Round(r * sin + t * cos);
                if (x < 0 || x >= w || y < 0 || y >= h) continue;
                int p = y * w + x;
                if (signal[p] > median + 2 * sigma) hit = 1;
                // A shadow edge also produces a positive high-pass response.
                // A real bright line rises above the sky on both sides.
                if (x >= 6 && x < w - 6 && y >= 6 && y < h - 6)
                {
                    a += Math.Clamp(bins[p] - bins[p - flank], -6 * sigma, 6 * sigma) / 3;
                    b += Math.Clamp(bins[p] - bins[p + flank], -6 * sigma, 6 * sigma) / 3;
                }
            }
            var old = recent[i % length];
            occupied += hit - old.Hit;
            left += a - old.Left;
            right += b - old.Right;
            recent[i % length] = (hit, a, b);
            if (occupied >= 47 && Math.Min(left, right) > length * 1.2f * sigma) return true;
        }
        return false;
    }

    // Locate bright peaks at one fifth of a sky tile. Average complete Bayer
    // quads and subtract a surrounding ring so diffuse light doesn't steer alignment.
    private static float[] BinPixels(ReadOnlySpan<float> pixels, int width, int height, int step)
    {
        int w = width / step, h = height / step;
        var bins = new float[w * h];
        for (int y = 0; y < h * step; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * width + x * step;
                float sum = 0;
                for (int i = 0; i < step; i++) sum += pixels[p + i];
                bins[y / step * w + x] += sum;
            }
        return bins;
    }

    private static Star[] FindStars(float[] bins, int w, int h, int step)
    {
        var peaks = new List<Star>();
        for (int y = 2; y < h - 2; y++)
            for (int x = 2; x < w - 2; x++)
            {
                int p = y * w + x;
                float level = bins[p];
                float bg = (bins[p - 2] + bins[p + 2] + bins[p - 2 * w] + bins[p + 2 * w]) / 4;
                if (level - bg < Math.Max(150 * step * step, bg * .12f)) continue;
                float sx = 0, sy = 0, mass = 0;
                bool maximum = true;
                for (int j = -1; j <= 1; j++)
                    for (int i = -1; i <= 1; i++)
                    {
                        float value = bins[p + j * w + i];
                        if (value > level) maximum = false;
                        float weight = Math.Max(0, value - bg);
                        sx += i * weight;
                        sy += j * weight;
                        mass += weight;
                    }
                if (maximum && mass > 0)
                    peaks.Add(new((x + .5f + sx / mass) / 5 - .5f, (y + .5f + sy / mass) / 5 - .5f, mass));
            }
        return peaks.OrderByDescending(p => p.Signal).Take(80).ToArray();
    }
}
