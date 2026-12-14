using System.Numerics;
using Windows.Foundation;

namespace Seiza.App.Rendering;

/// <summary>One frame of occupied screen space, shared by grid and object labels.</summary>
internal sealed class SolveLabelLayout(Size viewport)
{
    // Horizontal strips keep collision checks local even in a very dense field.
    private const int StripHeight = 32;
    private readonly Dictionary<int, List<Rect>> _strips = [];

    internal bool Contains(Vector2 center) =>
        center.X >= 0 && center.X < viewport.Width && center.Y >= 0 && center.Y < viewport.Height;

    internal bool TryMarker(Vector2 center)
    {
        if (!Contains(center)) return false;
        // Test a wider neighborhood than we reserve so the marker's own
        // label can still sit next to it. Zoom increases the separation.
        if (Intersects(new Rect(center.X - 24, center.Y - 16, 48, 32))) return false;
        Reserve(new Rect(center.X - 6, center.Y - 6, 12, 12));
        return true;
    }

    internal bool TryLabel(Rect ink, ref Vector2 position, float? leftAnchor)
    {
        if (TryPlace(ink, position)) return true;
        if (leftAnchor is not float left) return false;
        var alternate = new Vector2(left - (float)ink.Right, position.Y);
        if (!TryPlace(ink, alternate)) return false;
        position = alternate;
        return true;
    }

    private bool TryPlace(Rect ink, Vector2 position)
    {
        // DrawBounds includes glyph bearings. Leave space for the shadow and
        // some breathing room between neighboring lines of text.
        var bounds = new Rect(position.X + ink.X - 4, position.Y + ink.Y - 6,
            ink.Width + 8, ink.Height + 12);
        if (bounds.Left < 0 || bounds.Top < 0 || bounds.Right > viewport.Width ||
            bounds.Bottom > viewport.Height || Intersects(bounds)) return false;
        Reserve(bounds);
        return true;
    }

    private bool Intersects(Rect bounds)
    {
        for (int i = (int)bounds.Top / StripHeight; i <= (int)bounds.Bottom / StripHeight; i++)
        {
            if (!_strips.TryGetValue(i, out var strip)) continue;
            foreach (var other in strip)
                if (bounds.Left < other.Right && bounds.Right > other.Left &&
                    bounds.Top < other.Bottom && bounds.Bottom > other.Top) return true;
        }
        return false;
    }

    private void Reserve(Rect bounds)
    {
        for (int i = (int)bounds.Top / StripHeight; i <= (int)bounds.Bottom / StripHeight; i++)
        {
            if (!_strips.TryGetValue(i, out var strip)) _strips[i] = strip = [];
            strip.Add(bounds);
        }
    }
}
