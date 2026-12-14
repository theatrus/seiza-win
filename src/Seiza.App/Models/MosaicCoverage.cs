namespace Seiza.App.Models;

internal sealed record MosaicCoverage(
    int Width, int Height, byte[] Map, long[] Bins, long Contributions,
    uint Peak, int Channels, double? MedianSeamStep)
{
    public long Covered => Bins.Sum() - Bins[0];
    public double Fill => (double)Covered / Bins.Sum();
    public double Overlap => Covered == 0 ? 0 : 1 - (double)Bins[1] / Covered;
    public double MeanDepth => Covered == 0 ? 0 : (double)Contributions / Covered;

    // The native snapshot is interleaved. Use the least-covered channel so
    // partially populated RGB edges don't inflate the full-color footprint.
    private static uint Depth(ReadOnlySpan<uint> counts, int start, int channels)
    {
        uint depth = counts[start];
        for (int c = 1; c < channels; c++)
            depth = Math.Min(depth, counts[start + c]);
        return depth;
    }

    public static MosaicCoverage Analyze(int width, int height, int channels,
        ReadOnlySpan<uint> counts, ReadOnlySpan<float> image, CancellationToken token = default)
    {
        const int maxSide = 640;
        int block = (Math.Max(width, height) - 1) / maxSide + 1;
        int columns = (width - 1) / block + 1, rows = (height - 1) / block + 1;
        var map = new byte[columns * rows];
        var bins = new long[5];
        long contributions = 0;
        uint peak = 0;
        var steps = new List<double>();
        var votes = new int[columns * bins.Length];
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            int row = y * width * channels;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * channels;
                uint depth = Depth(counts, i, channels);
                peak = Math.Max(peak, depth);
                contributions += depth;
                int bin = (int)Math.Min(depth, 4u);
                bins[bin]++;
                votes[x / block * bins.Length + bin]++;
            }

            if ((y + 1) % block == 0 || y == height - 1)
            {
                // Only the display is reduced. Each tile shows its most frequent class.
                for (int x = 0; x < columns; x++)
                {
                    int start = x * bins.Length;
                    byte best = 0;
                    for (byte b = 1; b < bins.Length; b++)
                        if (votes[start + b] > votes[start + best]) best = b;
                    map[y / block * columns + x] = best;
                }
                Array.Clear(votes);
            }
        }

        // Probe both orientations on sparse scan lines, independent of thumbnail scale.
        int spacing = Math.Max(8, block);
        for (int y = spacing / 2; y < height; y += spacing)
        {
            token.ThrowIfCancellationRequested();
            SampleSteps(counts, image, channels, y * width * channels, channels, width, steps);
        }
        for (int x = spacing / 2; x < width; x += spacing)
        {
            token.ThrowIfCancellationRequested();
            SampleSteps(counts, image, channels, x * channels, width * channels, height, steps);
        }
        steps.Sort();
        double? median = steps.Count < 16 ? null :
            (steps[(steps.Count - 1) / 2] + steps[steps.Count / 2]) / 2;
        return new(columns, rows, map, bins, contributions, peak, channels, median);
    }

    private static void SampleSteps(ReadOnlySpan<uint> counts, ReadOnlySpan<float> image,
        int channels, int start, int stride, int length, List<double> steps)
    {
        Span<double> strip = stackalloc double[5];
        Span<double> levels = stackalloc double[4];
        for (int j = 10; j <= length - 10 && steps.Count < 65536; j++)
        {
            int edge = start + j * stride;
            uint left = Depth(counts, edge - stride, channels);
            uint right = Depth(counts, edge, channels);
            if (left == right || left == 0 || right == 0) continue;

            // Two stable five-pixel strips per side reject isolated coverage
            // holes. Extrapolate their medians to remove a linear sky gradient.
            bool valid = true;
            for (int band = 0; band < 4 && valid; band++)
            {
                for (int k = 0; k < strip.Length; k++)
                {
                    int i = edge + (band * 5 + k - 10) * stride;
                    double value = 0;
                    for (int c = 0; c < channels; c++) value += image[i + c];
                    if (!double.IsFinite(value) || Depth(counts, i, channels) != (band < 2 ? left : right))
                    {
                        valid = false;
                        break;
                    }
                    strip[k] = value / channels;
                }
                if (!valid) break;
                strip.Sort();
                levels[band] = strip[2];
            }
            if (valid)
                steps.Add(Math.Abs(1.5 * (levels[2] - levels[1]) - 0.5 * (levels[3] - levels[0])));
        }
    }
}
