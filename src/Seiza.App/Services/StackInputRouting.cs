using System.Text.Json;
using Seiza.App.Models;

namespace Seiza.App.Services;

internal enum StackInputKind { Empty, Exposures, Panels }
internal sealed record StackInputRoutingResult(string[] Lights, string[] Calibration, string[] Notes,
    IReadOnlyDictionary<string, string?> Filters, StackInputKind Kind);
internal static class StackInputRouting
{
    public static Task<StackInputRoutingResult> RouteAsync(IEnumerable<string> paths, CancellationToken token = default) =>
        RouteAsync(paths, StackInputKind.Empty, token);

    public static async Task<StackInputRoutingResult> RouteAsync(IEnumerable<string> paths, StackInputKind existing,
        CancellationToken token = default)
    {
        var lights = new List<string>();
        var masterLights = new List<string>();
        var calibration = new List<string>();
        var notes = new List<string>();
        var filters = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                CalibrationFrameProbe probe = await CalibrationService.ProbeAsync(path, token).ConfigureAwait(false);
                filters[path] = probe.Signature.Filter;
                if (probe.IsMaster && probe.Role == CalibrationFrameRoles.Light) masterLights.Add(path);
                else if (existing == StackInputKind.Panels)
                    notes.Add($"Set aside {Path.GetFileName(path)}: this stack contains prestacked panels.");
                else if (probe.Role is "bias" or "dark" or "dark-flat" or "flat") calibration.Add(path);
                else if (probe.IsMaster) notes.Add($"Set aside {Path.GetFileName(path)}: other master image.");
                else
                {
                    lights.Add(path);
                    if (probe.Role != CalibrationFrameRoles.Light) notes.Add($"{Path.GetFileName(path)}: unknown image type; offered as a light.");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { notes.Add($"Set aside {Path.GetFileName(path)}: {e.Message}"); }
        }
        // A recursive scan can include earlier integrations alongside their source exposures.
        StackInputKind kind = existing;
        if (lights.Count > 0 || calibration.Count > 0) kind = StackInputKind.Exposures;
        if (kind != StackInputKind.Exposures && masterLights.Count > 0)
        {
            kind = StackInputKind.Panels;
            SelectAnchor(masterLights, token);
            lights = masterLights;
        }
        else
        {
            foreach (string path in masterLights)
                notes.Add($"Set aside {Path.GetFileName(path)}: import prestacked panels separately from lights and calibration files.");
        }
        return new(lights.ToArray(), calibration.ToArray(), notes.ToArray(), filters, kind);
    }

    // The first panel anchors the projection. Starting near the field center limits
    // scale changes at the far edges. Keep import order without a complete sky solution.
    internal static bool SelectAnchor(List<string> panels, CancellationToken token)
    {
        if (panels.Count < 3) return false;
        var directions = new List<(string Path, double X, double Y, double Z)>();
        foreach (string path in panels)
        {
            token.ThrowIfCancellationRequested();
            var header = ImageSourceService.TryReadHeader(path);
            if (header?.Text("CTYPE1")?.StartsWith("RA---", StringComparison.Ordinal) != true ||
                header.Text("CTYPE2")?.StartsWith("DEC--", StringComparison.Ordinal) != true ||
                !header.Headers.TryGetValue("CRVAL1", out var ra) || ra.ValueKind != JsonValueKind.Number ||
                !header.Headers.TryGetValue("CRVAL2", out var dec) || dec.ValueKind != JsonValueKind.Number)
                return false;

            var (sinRa, cosRa) = Math.SinCos(double.DegreesToRadians(ra.GetDouble()));
            var (sinDec, cosDec) = Math.SinCos(double.DegreesToRadians(dec.GetDouble()));
            directions.Add((path, cosDec * cosRa, cosDec * sinRa, sinDec));
        }

        // A spherical mean handles fields crossing zero hours of right ascension.
        double x = directions.Sum(d => d.X), y = directions.Sum(d => d.Y), z = directions.Sum(d => d.Z);
        double length = Math.Sqrt(x * x + y * y + z * z);
        if (length < 1e-10) return false;
        var distances = directions.Select(d => Math.Acos(Math.Clamp(
            (d.X * x + d.Y * y + d.Z * z) / length, -1, 1))).ToArray();
        // Keep the scan order for nearly equidistant central panels and their neighbors.
        double threshold = distances.Min() * 1.05;
        int anchor = Array.FindIndex(distances, distance => distance <= threshold);
        if (anchor > 0)
        {
            string first = panels[anchor];
            panels.RemoveAt(anchor);
            panels.Insert(0, first);
        }
        return true;
    }
}
