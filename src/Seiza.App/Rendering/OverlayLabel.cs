using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.UI;

namespace Seiza.App.Rendering;

internal static class OverlayLabel
{
    internal static CanvasTextFormat CreateFormat(float size) => new()
    {
        FontFamily = "Segoe UI",
        FontSize = size,
        WordWrapping = CanvasWordWrapping.NoWrap,
    };

    internal static void Draw(CanvasDrawingSession drawing, string label, Vector2 position,
        Color foreground, Color shadow, CanvasTextFormat format, Size? viewport = null,
        SolveLabelLayout? placement = null, float? leftAnchor = null)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        // Shape the point label once for the eight shadow offsets and the foreground.
        using var layout = new CanvasTextLayout(drawing, label, format, 0, 0);
        if (placement is not null && !placement.TryLabel(layout.DrawBounds, ref position, leftAnchor))
            return;
        if (viewport is { } size)
        {
            // Include the one-DIP shadow and a further antialiasing margin.
            var bounds = layout.DrawBounds;
            if (position.X + bounds.Right < -2 || position.X + bounds.Left > size.Width + 2 ||
                position.Y + bounds.Bottom < -2 || position.Y + bounds.Top > size.Height + 2)
                return;
        }
        ReadOnlySpan<Vector2> offsets =
        [
            new(-1, -1), new(0, -1), new(1, -1),
            new(-1, 0), new(1, 0),
            new(-1, 1), new(0, 1), new(1, 1),
        ];
        foreach (Vector2 offset in offsets)
            drawing.DrawTextLayout(layout, position + offset, shadow);
        drawing.DrawTextLayout(layout, position, foreground);
    }
}
