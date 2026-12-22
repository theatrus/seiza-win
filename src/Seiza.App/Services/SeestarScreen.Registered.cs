namespace Seiza.App.Services;

internal static partial class SeestarScreen
{
    // Residuals are in camera coordinates. Align the reference sky to the
    // subject, then compare foreground motion in the original camera frame.
    private sealed record RegisteredFrame(SessionSample Sample, float[] Difference, BranchCurve? Curve, bool Local);

    private static float[] NormalizedSky(float[] bins, int width, int height, Field field)
    {
        int step = field.Tile / 5;
        if (step <= 0 || width / 5 != field.Columns || height / 5 != field.Rows ||
            field.Background <= 0) return [];
        float scale = step * step * field.Background;
        var sky = new float[field.Columns * field.Rows];
        // BinPixels contains sums. Clip stars before averaging each tile.
        for (int y = 0; y < field.Rows * 5; y++)
            for (int x = 0; x < field.Columns * 5; x++)
                sky[y / 5 * field.Columns + x / 5] +=
                    Math.Clamp(bins[y * width + x] / scale, .78f, 1.22f) / 25;
        return sky;
    }

    private static RegisteredFrame? MeasureRegistered(SessionSample sample, Field field,
        List<(string Path, Exposure Light)> window, bool candidate, CancellationToken token)
    {
        if (sample.Stars.Length < MinimumStars || field.Normalized.Length == 0) return null;
        var neighbors = new List<(double Delay, Field Field)>();
        foreach (var (path, light) in window)
        {
            if (path == sample.Path || light.Field is not { Normalized.Length: > 0 } other ||
                other.Stars.Length < MinimumStars ||
                SessionSample.Create(path, light.Filter, other) is not { } peer || peer.Key != sample.Key)
                continue;
            double delay = (sample.Time - peer.Time).Duration().TotalSeconds;
            if (delay is > 0 and <= 600) neighbors.Add((delay, other));
        }
        if (neighbors.Count < 3) return null;
        int w = field.Columns, h = field.Rows;
        var references = new List<(float[] Grid, Transform Map)>();
        var close = new List<(float[] Grid, Transform Map)>();
        foreach (var (_, other) in neighbors.OrderBy(n => n.Delay).Take(Radius))
        {
            token.ThrowIfCancellationRequested();
            if (Register(field.Stars, other.Stars) is not Transform map) continue;
            // On a mosaic a single shadow may affect most of the few
            // references covering one tile. Omit obvious obstructions.
            if (other.Peak < Threshold && other.Shadows is not ({ Connected: true } or { Branch: true }))
                references.Add((other.Normalized, map));
            var center = map.Apply(new Star(w / 2f, h / 2f));
            if (Math.Abs(center.X - w / 2f) <= 6 && Math.Abs(center.Y - h / 2f) <= 10)
                close.Add((other.Normalized, map));
            if (close.Count == 10) break;
        }
        bool local = close.Count < 6;
        if (local && (references.Count < 3 || field.Peak >= Threshold || field.ConnectedShadow)) return null;
        if (!local) references = close;
        else if (references.Count > 10) references.RemoveRange(10, references.Count - 10);

        var residual = SkyDifference(field.Normalized, references, w, h, local);
        if (residual == null) return null;
        var curve = candidate ? RegisteredCurve(field.Normalized, residual, w, h) : null;
        return new(sample, residual, curve, local);
    }

    private static float[]? SkyDifference(float[] sky, List<(float[] Grid, Transform Map)> references,
        int w, int h, bool local)
    {
        var difference = new float[sky.Length];
        var scratch = new float[sky.Length];
        Span<float> values = stackalloc float[10];
        int count = 0;
        for (int p = 0; p < sky.Length; p++)
        {
            int n = 0;
            foreach (var (grid, map) in references)
            {
                var u = map.Apply(new Star(p % w, p / w));
                if (u.X < 0 || u.Y < 0 || u.X >= w - 1 || u.Y >= h - 1) continue;
                int x = (int)u.X, y = (int)u.Y, q = y * w + x;
                float dx = u.X - x, dy = u.Y - y;
                values[n++] = (1 - dy) * ((1 - dx) * grid[q] + dx * grid[q + 1]) +
                    dy * ((1 - dx) * grid[q + w] + dx * grid[q + w + 1]);
            }
            if (n >= 3) scratch[count++] = difference[p] = Median(values[..n]) - sky[p];
            else difference[p] = float.NaN;
        }
        if (count < (local ? 128 : sky.Length * .9)) return null;
        float baseline = Median(scratch.AsSpan(0, count));
        var covered = new bool[sky.Length];
        for (int i = 0; i < difference.Length; i++)
        {
            covered[i] = float.IsFinite(difference[i]);
            difference[i] = covered[i] ? Math.Clamp(difference[i] - baseline, -.07f, .07f) : 0;
        }
        Blur(difference, scratch, w, h, 1, w);
        Blur(scratch, difference, h, w, w, 1);
        count = 0;
        for (int i = 0; i < difference.Length; i++)
            if (covered[i]) scratch[count++] = Math.Abs(difference[i]);
        float noise = Math.Max(.007f, 1.4826f * Median(scratch.AsSpan(0, count)));
        for (int i = 0; i < difference.Length; i++)
            difference[i] = covered[i] ? difference[i] / noise : float.NaN;
        return difference;
    }

    private static BranchCurve? RegisteredCurve(float[] sky, float[] residual, int w, int h)
    {
        var points = new List<int>();
        var mask = new bool[sky.Length];
        for (int p = 0; p < mask.Length; p++)
            if (residual[p] > 1.7f)
            {
                mask[p] = true;
                points.Add(p);
            }
        if (FitCurve(mask, points, w, h) is not { } curve) return null;

        // Require an independent dip in the subject itself. Shadows or
        // bright stars in the reference alone must not reject a clear frame.
        var scratch = new float[sky.Length];
        var smooth = new float[sky.Length];
        Blur(sky, scratch, w, h, 1, w);
        Blur(scratch, smooth, h, w, w, 1);
        float dip = 0;
        int pitch = curve.Pitch;
        foreach (int p in curve.Path)
        {
            if (!float.IsFinite(residual[p])) return null;
            int across = pitch == 1 ? p % w : p / w;
            if (across < 4 || across >= (pitch == 1 ? w : h) - 4) continue;
            float center = Math.Min(smooth[p], Math.Min(smooth[p - pitch], smooth[p + pitch]));
            float side = Math.Min(smooth[p - 4 * pitch], smooth[p + 4 * pitch]);
            dip += Math.Clamp(side - center, -.04f, .04f);
        }
        return dip >= .012f * curve.Path.Length ? curve : null;
    }

    private static bool ConfirmRegistered(RegisteredFrame frame, List<RegisteredFrame> window)
    {
        if (frame.Curve is not { } curve) return false;
        var sample = frame.Sample;
        int w = sample.Key.Width, h = sample.Key.Height;
        int strong = 0, supporting = 0;
        foreach (var peer in window.Where(p => p.Sample.Key == sample.Key && p.Sample.Time != sample.Time)
            .OrderBy(p => (p.Sample.Time - sample.Time).Duration()).Take(4))
        {
            if ((peer.Sample.Time - sample.Time).Duration().TotalSeconds > 60) break;
            float best = 0;
            for (int shift = -2; shift <= 2; shift++)
            {
                float sum = 0;
                int covered = 0;
                foreach (int p in curve.Path)
                {
                    int across = curve.Pitch == 1 ? p % w : p / w;
                    if (across + shift < 0 || across + shift >= (curve.Pitch == 1 ? w : h)) continue;
                    float value = peer.Difference[p + shift * curve.Pitch];
                    if (!float.IsFinite(value)) continue;
                    sum += Math.Clamp(value, -2, 3);
                    covered++;
                }
                if (covered * 4 >= curve.Path.Length * 3) best = Math.Max(best, sum / curve.Path.Length);
            }
            if (best >= 1) strong++;
            if (best >= .5f) supporting++;
        }
        return strong >= 2 && supporting >= 3;
    }
}
