using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Seiza.App.Rendering;
using Windows.UI;
using Xunit;

namespace Seiza.App.Windows.Tests;

public sealed class OverlayLabelTests
{
    [Theory]
    [InlineData(false, 96, 20)]
    [InlineData(true, 144, 13.5f)]
    [InlineData(true, 96, 72)]
    public void MatchesPointTextAndShadowAtViewportEdges(bool software, float dpi, float size)
    {
        using var device = new CanvasDevice(software);
        using var target = new CanvasRenderTarget(device, 320, 200, dpi);
        using var original = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = size };
        using var format = OverlayLabel.CreateFormat(size);
        var foreground = Color.FromArgb(255, 220, 100, 120);
        var shadow = Color.FromArgb(220, 0, 0, 0);
        (string Text, Vector2 Position)[] labels =
        [
            ("NGC 224", new(-25.5f, -5.5f)), ("α Cen", new(283, 38)),
            ("12h 34′", new(110.5f, 103.75f)), ("2.50", new(32, 184)),
            ("Outside", new(-720, 20)), ("Below", new(120, 230)),
        ];

        byte[] Render(bool legacy, bool clip)
        {
            using (var drawing = target.CreateDrawingSession())
            {
                drawing.Clear(Color.FromArgb(255, 64, 72, 80));
                foreach (var (label, position) in labels)
                {
                    if (legacy)
                    {
                        for (int y = -1; y <= 1; y++)
                            for (int x = -1; x <= 1; x++)
                                if (x != 0 || y != 0)
                                    drawing.DrawText(label, position + new Vector2(x, y), shadow, original);
                        drawing.DrawText(label, position, foreground, original);
                    }
                    else
                        OverlayLabel.Draw(drawing, label, position, foreground, shadow, format, clip ? target.Size : null);
                }
            }
            return target.GetPixelBytes();
        }

        byte[] baseline = Render(true, false);
        Assert.Equal(baseline, Render(false, false));
        Assert.Equal(baseline, Render(false, true));
    }
}
