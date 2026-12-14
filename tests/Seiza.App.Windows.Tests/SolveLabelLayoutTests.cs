using System.Numerics;
using Microsoft.Graphics.Canvas;
using Seiza.App.Models;
using Seiza.App.Rendering;
using Windows.Foundation;
using Xunit;

namespace Seiza.App.Windows.Tests;

public sealed class SolveLabelLayoutTests
{
    [Fact]
    public void DenseMosaicAdmitsMoreLabelsAsScreenSeparationIncreases()
    {
        // Keep the same 3,180 candidates in view to isolate spacing from clipping.
        var random = new Random(42);
        var centers = Enumerable.Range(0, 3180)
            .Select(_ => new Vector2(random.Next(21790), random.Next(29265))).ToArray();
        int CountLabels(float scale)
        {
            var layout = new SolveLabelLayout(new Size(21790 * scale, 29265 * scale));
            int count = 0;
            foreach (Vector2 source in centers)
            {
                Vector2 center = source * scale;
                if (!layout.TryMarker(center)) continue;
                Vector2 position = center + new Vector2(11, -7);
                if (layout.TryLabel(new Rect(0, 2, 72, 12), ref position, center.X - 11)) count++;
            }
            return count;
        }

        int fit = CountLabels(.026f);
        int medium = CountLabels(.125f);
        int full = CountLabels(1);
        Assert.InRange(fit, 1, 220);
        Assert.True(fit < medium && medium < full);
        Assert.InRange(full, 3000, centers.Length);
    }

    [Fact]
    public void InkAcrossStripBoundariesBlocksLabelsAndMovesEdgeTextLeft()
    {
        var layout = new SolveLabelLayout(new Size(320, 200));
        var ink = new Rect(-2, 2, 65, 14);
        Vector2 first = new(60, 23), overlap = new(102, 34), edge = new(310, 100);
        Assert.True(layout.TryLabel(ink, ref first, null));
        Assert.False(layout.TryLabel(ink, ref overlap, null));
        Assert.True(layout.TryLabel(ink, ref edge, 280));
        Assert.Equal(280, edge.X + ink.Right);
        Assert.False(layout.TryMarker(new(245, 110)));
        Assert.False(layout.TryMarker(new(-1, 110)));
    }

    [Fact]
    public void ZoomRevealsLowerRankedNeighborsWithoutEnlargingThePrimaryLabel()
    {
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 360, 200, 96);
        var primary = new SolveObjectPoint
        {
            Name = "M 38", Kind = "cluster", Source = "Messier", X = 1000, Y = 1000, Prominence = .9,
        };
        var faint = new SolveObjectPoint
        {
            Name = "PGC 1234", Kind = "galaxy", Source = "PGC", X = 1100, Y = 1000, Prominence = .01,
        };
        var options = new OverlayOptions { ShowFieldCenter = false, ShowCoordinateGrid = false };
        byte[] Render(float scale, params SolveObjectPoint[] objects)
        {
            var solve = new SolveResult { Wcs = new(), ObjectPositions = objects };
            var renderer = new SolveOverlayRenderer(solve, 21790, 29265);
            using (var drawing = target.CreateDrawingSession())
            {
                drawing.Clear(global::Windows.UI.Color.FromArgb(255, 0, 0, 0));
                renderer.Draw(drawing, options, scale, scale, new Vector2(80, 100) - new Vector2(1000 * scale), target.Size);
            }
            return target.GetPixelBytes();
        }

        var single = Render(1, primary);
        Assert.Equal(single, Render(.03125f, faint, primary));
        Assert.Equal(single, Render(4, primary));
        Assert.NotEqual(single, Render(1, faint, primary));
        options.HiddenDeepSkyCatalogs.Add(DeepSkyCatalog.Messier);
        Assert.Equal(Render(.03125f, faint), Render(.03125f, primary, faint));
        options.HiddenDeepSkyCatalogs.Clear();
        options.ShowObjectLabels = false;
        Assert.NotEqual(single, Render(1, primary));
    }
}
