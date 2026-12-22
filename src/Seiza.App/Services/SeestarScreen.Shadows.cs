namespace Seiza.App.Services;

internal static partial class SeestarScreen
{
    internal sealed record ShadowMap(int Width, int Height, bool Connected, bool Branch, bool Broad,
        bool[] Mask, int[] Points, float[] Edges, BranchCurve? Curve);

    internal static bool HasConnectedShadow(float[] bins, int width, int height) =>
        MeasureShadows(bins, width, height)?.Connected == true;

    // Use every binned pixel for this pass. The sparse sky grid can lose
    // a low-contrast shadow in the noise of a single tile.
    private static ShadowMap? MeasureShadows(float[] bins, int width, int height)
    {
        int w = width / 5, h = height / 5;
        if (w < 9 || h < 9 || Math.Max(w, h) < 16) return null;
        var grid = new float[w * h];
        Span<float> samples = stackalloc float[25];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                for (int j = 0; j < 5; j++)
                    bins.AsSpan((5 * y + j) * width + 5 * x, 5).CopyTo(samples[(5 * j)..]);
                samples.Sort();
                grid[y * w + x] = samples[12];
            }

        var scratch = new float[grid.Length];
        grid.CopyTo(scratch, 0);
        float background = Median(scratch);
        if (background <= 0) return null;
        int n = 0;
        for (int y = 0; y < h; y++)
            for (int x = 1; x < w; x++)
            {
                int p = y * w + x;
                scratch[n++] = Math.Abs(grid[p] - grid[p - 1]);
            }
        float sigma = 1.048f * Median(scratch.AsSpan(0, n));
        Blur(grid, scratch, w, h, 1, w);
        Blur(scratch, grid, h, w, w, 1);

        // Require brighter sky on both sides of a dip. A one-sided
        // gradient or bright star alone is insufficient.
        var dark = new bool[grid.Length];
        var branch = new bool[grid.Length];
        var faint = new bool[grid.Length];
        var points = new List<int>();
        int candidates = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                float center = grid[p];
                if (center >= background - .4f * sigma) continue;
                float side = 0;
                if (x >= 4 && x < w - 4) side = Math.Min(grid[p - 4], grid[p + 4]);
                if (y >= 4 && y < h - 4)
                    side = Math.Max(side, Math.Min(grid[p - 4 * w], grid[p + 4 * w]));
                if (center >= .985f * side || center >= side - .75f * sigma) continue;
                faint[p] = true;
                points.Add(p);
                if (center >= background - .75f * sigma) continue;
                branch[p] = center < .979f * side && center < side - .9f * sigma;
                if (center < (1 - Threshold) * side && center < side - 1.25f * sigma)
                {
                    dark[p] = true;
                    candidates++;
                }
            }
        bool connected = HasLongComponent(dark, w, h, candidates);
        bool broken = !connected && HasBranch(branch, points, w, h);
        var edges = MeasureEdges(grid, w, h, background);
        bool broad = !connected && !broken && HasBroadShadow(grid, scratch, dark, w, h, background, sigma);
        var curve = connected || broken || broad ? null : FitCurve(faint, points, w, h);
        return new(w, h, connected, broken, broad, faint, points.ToArray(), edges, curve);
    }

    internal sealed record BranchCurve(int[] Path, int Pitch);

    // Fit a quadratic between two observed dips. Vary the midpoint
    // displacement from the chord, scoring each longitudinal step once.
    private static BranchCurve? FitCurve(bool[] mask, List<int> points, int w, int h)
    {
        // Dense masks can match a curve by chance.
        if (points.Count < 14 || points.Count > mask.Length / 10) return null;
        return FitSpan(mask, points, w, h, 32) ?? FitSpan(mask, points, w, h, 26);
    }

    private static BranchCurve? FitSpan(bool[] mask, List<int> points, int w, int h, int span)
    {
        int third = (span + 1) / 3;
        int best = 0;
        BranchCurve? result = null;
        Span<int> path = stackalloc int[span + 1];
        foreach (int start in points)
        {
            for (int axis = 0; axis < 2; axis++)
            {
                int stride = axis == 0 ? 1 : w, pitch = axis == 0 ? w : 1;
                int x = axis == 0 ? start % w : start / w;
                int y = axis == 0 ? start / w : start % w;
                int across = axis == 0 ? h : w;
                if (x + span >= (axis == 0 ? w : h) || y < 1 || y >= across - 1) continue;
                for (int rise = Math.Max(1 - y, -span); rise <= Math.Min(across - 2 - y, span); rise++)
                {
                    if (!mask[start + span * stride + rise * pitch]) continue;
                    for (int bend = -6; bend <= 6; bend++)
                    {
                        int hits = 0, direct = 0, section = 0, gap = 0;
                        for (int i = 0; i <= span; i++)
                        {
                            float t = (float)i / span;
                            int offset = (int)MathF.Round(t * rise + 4 * bend * t * (1 - t));
                            if (y + offset < 1 || y + offset >= across - 1) break;
                            int p = start + i * stride + offset * pitch;
                            if (mask[p] || mask[p - pitch] || mask[p + pitch])
                            {
                                path[hits++] = p;
                                if (mask[p]) direct++;
                                section++;
                                gap = 0;
                            }
                            else if (++gap > 10) break;
                            if ((i + 1) % third != 0) continue;
                            if (section < 3) break;
                            section = 0;
                            if (i == span && hits >= 14 && direct >= 10 && hits + direct > best)
                            {
                                best = hits + direct;
                                result = new(path[..hits].ToArray(), pitch);
                            }
                        }
                    }
                }
            }
        }
        return result;
    }

    private static bool ConfirmCurve(List<(string Path, Exposure Light)> window, int at, BranchCurve curve)
    {
        var (path, light) = window[at];
        if (light.Field is not { Shadows: { } source } field ||
            SessionSample.Create(path, light.Filter, field) is not { } frame) return false;
        int controls = 0;
        bool supported = false;
        foreach (var (otherPath, other) in window)
        {
            if (otherPath == path || other.Field is not { Shadows: { } map } neighbor ||
                map.Width != source.Width || map.Height != source.Height ||
                SessionSample.Create(otherPath, other.Filter, neighbor) is not { } sample ||
                sample.Key != frame.Key) continue;
            double seconds = (sample.Time - frame.Time).Duration().TotalSeconds;
            if (seconds <= 0 || seconds > 600) continue;
            // A heavily shaded neighbor overlaps unrelated paths and
            // cannot establish that this particular curve recurred.
            if (map.Points.Length > map.Mask.Length / 10) continue;
            int hits = 0;
            foreach (int p in curve.Path)
            {
                int pitch = curve.Pitch;
                if (map.Mask[p] || map.Mask[p - pitch] || map.Mask[p + pitch]) hits++;
            }
            if (hits <= 4) controls++;
            // Only count positions supported in both frames, not
            // unrelated dips in the gaps between branch segments.
            if (seconds <= 60 && hits >= 9 && hits * 2 >= curve.Path.Length) supported = true;
            if (supported && controls >= 3) return true;
        }
        return false;
    }

    // Compare equally wide strips to cancel the noise bias of taking
    // a minimum. Ignore corners and cap each sample so a short notch
    // cannot dominate the contrast along the whole border.
    private static float[] MeasureEdges(float[] grid, int w, int h, float background)
    {
        if (Math.Min(w, h) < 32) return [];
        return [Contrast(0, 1, w, w), Contrast((h - 1) * w, 1, -w, w),
            Contrast(0, w, 1, h), Contrast(w - 1, w, -1, h)];

        float Contrast(int origin, int along, int inward, int length)
        {
            float total = 0;
            for (int i = 4; i < length - 4; i++)
            {
                int p = origin + i * along;
                float edge = float.MaxValue, inside = background;
                for (int j = 0; j < 7; j++)
                {
                    edge = Math.Min(edge, grid[p + j * inward]);
                    inside = Math.Min(inside, grid[p + (j + 8) * inward]);
                }
                total += Math.Clamp((inside - edge) / background, -.02f, .05f);
            }
            return total / (length - 8);
        }
    }

    private static bool HasEdgeShadow(List<(string Path, Exposure Light)> window, int at, RegisteredFrame? frameMap)
    {
        var (path, light) = window[at];
        if (light.Field is not { Shadows.Edges: { Length: 4 } scores } field ||
            field.Stars.Length < MinimumStars || scores.Max() < .013f ||
            SessionSample.Create(path, light.Filter, field) is not { } frame)
            return false;

        Span<float> controls = stackalloc float[2 * Radius];
        for (int side = 0; side < scores.Length; side++)
        {
            // A dark side opposite a very bright side can simply be a
            // gradient across the frame. Pairs are top/bottom, left/right.
            if (scores[side] < .013f || scores[side ^ 1] < -.015f) continue;
            int count = 0;
            float adjacent = 0;
            foreach (var (otherPath, other) in window)
            {
                if (otherPath == path || other.Field is not { Shadows.Edges: { Length: 4 } edges } neighbor ||
                    SessionSample.Create(otherPath, other.Filter, neighbor) is not { } sample ||
                    sample.Key != frame.Key) continue;
                double seconds = (sample.Time - frame.Time).Duration().TotalSeconds;
                if (seconds <= 0 || seconds > 600) continue;
                if (neighbor.Stars.Length < MinimumStars) continue;
                if (seconds <= 60 && edges[side ^ 1] >= -.015f)
                    adjacent = Math.Max(adjacent, edges[side]);
                // A shadow in the inner reference strip can make an
                // ordinary edge look unusually dark in the next frame.
                if (neighbor.Peak < Threshold && neighbor.Shadows is { Connected: false, Branch: false, Broad: false })
                    controls[count++] = edges[side];
            }
            if (count < 6) continue;
            controls[..count].Sort();
            // Use the clearer quarter of the session so several affected
            // exposures in a row can still be distinguished from vignetting.
            float baseline = Math.Max(0, controls[count / 4]);
            if (scores[side] < baseline + .012f || adjacent < baseline + .01f) continue;
            if (frameMap is not { Local: true } ||
                EdgeRemainsAfterRegistration(frameMap.Difference, field.Columns, field.Rows, side)) return true;
        }
        return false;
    }

    // A mosaic can put a different part of a nebula on the same sensor
    // edge. Compare the strongest residual in each strip after aligning
    // the stars. Missing overlap is not evidence against an edge shadow.
    internal static bool EdgeRemainsAfterRegistration(float[] residual, int w, int h, int side)
    {
        var (origin, along, inward, length) = side switch
        {
            0 => (0, 1, w, w),
            1 => ((h - 1) * w, 1, -w, w),
            2 => (0, w, 1, h),
            _ => (w - 1, w, -1, h)
        };
        float total = 0;
        int covered = 0;
        for (int i = 4; i < length - 4; i++)
        {
            int p = origin + i * along;
            float edge = float.NegativeInfinity, inside = float.NegativeInfinity;
            for (int j = 0; j < 7; j++)
            {
                float a = residual[p + j * inward], b = residual[p + (j + 8) * inward];
                if (!float.IsFinite(a) || !float.IsFinite(b)) continue;
                edge = Math.Max(edge, a);
                inside = Math.Max(inside, b);
            }
            if (!float.IsFinite(edge)) continue;
            total += Math.Clamp(edge - inside, -3, 3);
            covered++;
        }
        // Require half a noise scale of extra dimming across the strip.
        return covered * 2 < length - 8 || total >= .5f * covered;
    }

    // Gaussian variances add. Starting from the fine pass, two and four
    // total passes give scales of 1.13 and 1.6 tiles. Move the comparison
    // samples outward with the blur so they clear the wider shadow.
    private static bool HasBroadShadow(float[] grid, float[] scratch, bool[] mask, int w, int h,
        float background, float sigma)
    {
        var points = new List<int>();
        for (int pass = 2; pass <= 4; pass++)
        {
            Blur(grid, scratch, w, h, 1, w);
            Blur(scratch, grid, h, w, w, 1);
            if (pass == 3) continue;

            int radius = pass == 2 ? 6 : 8;
            float ratio = pass == 2 ? .983f : .986f;
            float noise = sigma * (pass == 2 ? .64f : .5f);
            points.Clear();
            Array.Clear(mask);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    float center = grid[p];
                    if (center >= background - .8f * noise) continue;
                    float side = 0;
                    if (x >= radius && x < w - radius)
                        side = Math.Min(grid[p - radius], grid[p + radius]);
                    if (y >= radius && y < h - radius)
                        side = Math.Max(side, Math.Min(grid[p - radius * w], grid[p + radius * w]));
                    if (center >= ratio * side || center >= side - noise) continue;
                    mask[p] = true;
                    points.Add(p);
                }
            // Smoothing spreads isolated dips. Require longer, denser
            // support here than for the fine, interrupted-branch check.
            if (HasBranch(mask, points, w, h, span: 22, minimum: 17)) return true;
        }
        return false;
    }

    private static bool HasLongComponent(bool[] dark, int w, int h, int candidates)
    {
        const int minSpan = 16;
        if (candidates < minSpan) return false;
        var pending = new Stack<int>();
        for (int start = 0; start < dark.Length; start++)
        {
            if (!dark[start]) continue;
            int left = start % w, right = left, top = start / w, bottom = top;
            dark[start] = false;
            pending.Push(start);
            while (pending.TryPop(out int p))
            {
                int x = p % w, y = p / w;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                if (right - left + 1 >= minSpan || bottom - top + 1 >= minSpan) return true;
                // Include diagonal neighbors, but never bridge a gap.
                for (int j = Math.Max(0, y - 1); j <= Math.Min(h - 1, y + 1); j++)
                    for (int i = Math.Max(0, x - 1); i <= Math.Min(w - 1, x + 1); i++)
                    {
                        int q = j * w + i;
                        if (!dark[q]) continue;
                        dark[q] = false;
                        pending.Push(q);
                    }
            }
        }
        return false;
    }

    // Follow a short tangent in either major axis. A tile of lateral
    // freedom allows curvature, but each longitudinal step counts once.
    private static bool HasBranch(bool[] mask, List<int> points, int w, int h,
        int span = 18, int minimum = 12)
    {
        if (points.Count < minimum) return false;
        foreach (int p in points)
        {
            if (!mask[p]) continue;
            for (int slope = -4; slope <= 4; slope++)
                if (Trace(p % w, p / w, slope, w, h, 1, w) ||
                    Trace(p / w, p % w, slope, h, w, w, 1)) return true;
        }
        return false;

        bool Trace(int x, int y, int slope, int length, int across, int stride, int pitch)
        {
            if (x + span > length) return false;
            int hits = 1, gap = 0;
            for (int step = 1; step < span; step++)
            {
                int offset = y + (int)MathF.Round(step * slope / 4f);
                if (offset < 0 || offset >= across) return false;
                int q = (x + step) * stride + offset * pitch;
                if (mask[q] || (offset > 0 && mask[q - pitch]) ||
                    (offset + 1 < across && mask[q + pitch]))
                {
                    hits++;
                    gap = 0;
                }
                else if (++gap > 6) return false;
            }
            return hits >= minimum && gap == 0;
        }
    }

    private static bool HasMovingShadow(List<(string Path, Exposure Light)> window, int at)
    {
        // Try the current frame at either end as well as in the middle.
        for (int i = Math.Max(0, at - 2); i <= at && i + 2 < window.Count; i++)
        {
            var first = window[i];
            var mid = window[i + 1];
            var last = window[i + 2];
            if (first.Light.Field is not { Shadows: { } a } fa ||
                mid.Light.Field is not { Shadows: { } b } fb ||
                last.Light.Field is not { Shadows: { } c } fc ||
                a.Points.Length < 10 || b.Points.Length < 10 || c.Points.Length < 10 ||
                a.Width != b.Width || b.Width != c.Width || a.Height != b.Height || b.Height != c.Height)
                continue;
            var start = SessionSample.Create(first.Path, first.Light.Filter, fa);
            var middle = SessionSample.Create(mid.Path, mid.Light.Filter, fb);
            var end = SessionSample.Create(last.Path, last.Light.Filter, fc);
            if (start is null || middle is null || end is null ||
                start.Key != middle.Key || middle.Key != end.Key) continue;
            double t1 = (middle.Time - start.Time).TotalSeconds, t2 = (end.Time - middle.Time).TotalSeconds;
            if (Math.Min(t1, t2) <= 0 || Math.Max(t1, t2) > Math.Min(90, 2 * Math.Min(t1, t2))) continue;
            if (TracksShadow(a, b, c, fa.Stars, fb.Stars, fc.Stars)) return true;
        }
        return false;
    }

    private static bool TracksShadow(ShadowMap a, ShadowMap b, ShadowMap c,
        Star[] first, Star[] middle, Star[] last)
    {
        int w = b.Width, h = b.Height;
        int stationary = b.Points.Count(p => a.Mask[p] && c.Mask[p]);
        // Require three-way overlap above both chance and fixed structure.
        int required = Math.Max(10, stationary + 5);
        required = Math.Max(required, (int)Math.Ceiling(.2 * b.Points.Length));
        if (required > Math.Min(a.Points.Length, c.Points.Length)) return false;
        int best = 0;
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int delta = dy * w + dx, count = 0;
                int left = w, right = 0, top = h, bottom = 0;
                foreach (int p in b.Points)
                {
                    int x = p % w, y = p / w;
                    if (x < Math.Abs(dx) || x >= w - Math.Abs(dx) ||
                        y < Math.Abs(dy) || y >= h - Math.Abs(dy) ||
                        !a.Mask[p - delta] || !c.Mask[p + delta]) continue;
                    count++;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
                if (Math.Max(right - left, bottom - top) >= 10) best = Math.Max(best, count);
            }

        // Compare the best track with the actual sky overlap. A long dip
        // can match several shifts along its length, even when sky-fixed.
        if (best < required || Register(middle, first) is not Transform before ||
            Register(middle, last) is not Transform after) return false;
        int registered = 0;
        foreach (int p in b.Points)
        {
            var tile = new Star(p % w, p / w);
            if (Contains(a, before.Apply(tile)) && Contains(c, after.Apply(tile))) registered++;
        }
        return best >= registered + 5;

        static bool Contains(ShadowMap frame, Star point)
        {
            int x = (int)MathF.Round(point.X), y = (int)MathF.Round(point.Y);
            return (uint)x < frame.Width && (uint)y < frame.Height && frame.Mask[y * frame.Width + x];
        }
    }

    private static float Median(Span<float> values)
    {
        values.Sort();
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
    }

    // One separable Gaussian pass (sigma 0.8 tiles), extending the edge
    // samples so padding cannot create a false shadow.
    private static void Blur(float[] source, float[] target, int length, int lines, int stride, int pitch)
    {
        ReadOnlySpan<float> weights = [.49867645f, .22831072f, .02191031f, .00044074f];
        for (int line = 0; line < lines; line++)
            for (int i = 0; i < length; i++)
            {
                int origin = line * pitch;
                int p = origin + i * stride;
                float sum = source[p] * weights[0];
                for (int k = 1; k < weights.Length; k++)
                    sum += weights[k] * (source[origin + Math.Max(0, i - k) * stride] +
                        source[origin + Math.Min(length - 1, i + k) * stride]);
                target[p] = sum;
            }
    }
}
