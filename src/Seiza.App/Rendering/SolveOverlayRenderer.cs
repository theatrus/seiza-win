using System.Globalization;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Seiza.App.Models;
using Windows.Foundation;
using Windows.UI;

namespace Seiza.App.Rendering;

internal sealed class SolveOverlayRenderer
{
    private const int GridSamples = 96;
    private const float ScreenStrokeWidth = 1.35f;

    private static readonly double[] GridStepsDegrees =
    [
        1.0 / 3600, 2.0 / 3600, 5.0 / 3600, 10.0 / 3600, 15.0 / 3600,
        30.0 / 3600, 1.0 / 60, 2.0 / 60, 5.0 / 60, 10.0 / 60,
        15.0 / 60, 30.0 / 60, 1, 2, 5, 10, 15, 30, 45, 90,
    ];

    private static readonly Color NamedStarColor = ColorFromHex(0xFFD479);
    private static readonly Color DetectedStarColor = ColorFromHex(0xB7A6FF);
    private static readonly Color TransientColor = ColorFromHex(0xFF7BE0);
    private static readonly Color CometColor = ColorFromHex(0x7BFFD0);
    private static readonly Color AsteroidColor = ColorFromHex(0xFFB36B);
    private static readonly Color FieldStarColor = ColorFromHex(0xEEF7FF);
    private static readonly Color GridColor = ColorFromHex(0x7DDBE8, 175);
    private static readonly Color GridLabelColor = ColorFromHex(0xB9F3F7);
    private static readonly Color CenterColor = ColorFromHex(0xF2C66D);
    private static readonly Color LabelShadowColor = Color.FromArgb(220, 0, 0, 0);

    private readonly SolveResult _result;
    private readonly SolveObjectPoint[] _rankedObjects;
    private readonly double _sourceWidth;
    private readonly double _sourceHeight;
    private readonly List<GridLine> _gridLines;

    public SolveOverlayRenderer(SolveResult result, int sourceWidth, int sourceHeight)
    {
        _result = result;
        // Sort once per solution. Stable ties also keep the layout repeatable on pan.
        _rankedObjects = result.ObjectPositions
            .OrderByDescending(item => item.Prominence ?? (string.IsNullOrWhiteSpace(item.CommonName) ? 0 : 0.05))
            .ThenByDescending(item => item.SemiMajorPixels)
            .ToArray();
        _sourceWidth = sourceWidth;
        _sourceHeight = sourceHeight;
        _gridLines = BuildCoordinateGrid();
    }

    public void Draw(
        CanvasDrawingSession drawingSession,
        OverlayOptions options,
        float scaleX,
        float scaleY,
        Vector2 offset,
        Size? viewport = null)
    {
        // Export tiles have no viewport. Keep the original source-space layout
        // across all tiles, independently of the interactive zoom and pan.
        var layout = viewport is { } size ? new SolveLabelLayout(size) : null;
        const float stroke = ScreenStrokeWidth;
        float markerScale = (MathF.Abs(scaleX) + MathF.Abs(scaleY)) / 2;
        float sourceFontSize = MathF.Max((float)_sourceWidth / 75, 14);
        float fontSize = layout is null ? sourceFontSize * markerScale : 13;

        if (options.ShowCoordinateGrid)
        {
            DrawGrid(drawingSession, scaleX, scaleY, offset, stroke, markerScale, layout);
        }

        if (options.ShowFieldStars)
        {
            DrawFieldStars(drawingSession, scaleX, scaleY, offset, stroke, markerScale);
        }

        using var objectFormat = options.ShowObjectLabels && _result.ObjectPositions.Length > 0
            ? OverlayLabel.CreateFormat(fontSize) : null;
        foreach (SolveObjectPoint item in layout is null ? _result.ObjectPositions : _rankedObjects)
        {
            if (!ShouldDraw(item, options))
            {
                continue;
            }

            DrawObject(
                drawingSession,
                item,
                options,
                scaleX,
                scaleY,
                offset,
                stroke,
                objectFormat,
                layout,
                sourceFontSize,
                fontSize,
                markerScale);
        }

        if (options.ShowDetectedStars)
        {
            DrawDetectedStars(drawingSession, scaleX, scaleY, offset, stroke, markerScale);
        }

        if (options.ShowFieldCenter)
        {
            DrawFieldCenter(drawingSession, scaleX, scaleY, offset, stroke, fontSize);
        }
    }

    private void DrawGrid(
        CanvasDrawingSession drawingSession,
        float scaleX,
        float scaleY,
        Vector2 offset,
        float stroke,
        float markerScale,
        SolveLabelLayout? layout)
    {
        float sourceGridFontSize = MathF.Max(
            MathF.Min(MathF.Max((float)_sourceWidth / 60, 18), (float)_sourceWidth / 18),
            6);
        float fontSize = layout is null ? sourceGridFontSize * markerScale : 12;
        if (_gridLines.Count == 0) return;
        using var gridFormat = OverlayLabel.CreateFormat(fontSize);
        foreach (GridLine line in _gridLines)
        {
            DrawPolyline(drawingSession, line.Points, GridColor, stroke, scaleX, scaleY, offset, false);
            if (line.Points.Count > 0)
            {
                OverlayLabel.Draw(
                    drawingSession,
                    line.Label,
                    Transform(line.Points[0], scaleX, scaleY, offset) +
                        new Vector2(MathF.Max(4, 4 * markerScale), MathF.Max(3, 3 * markerScale)),
                    GridLabelColor, LabelShadowColor, gridFormat, placement: layout);
            }
        }
    }

    private void DrawFieldStars(
        CanvasDrawingSession drawingSession,
        float scaleX,
        float scaleY,
        Vector2 offset,
        float stroke,
        float markerScale)
    {
        float radius = MathF.Max((float)_sourceWidth / 1300, 2.5f) * markerScale;
        foreach (SolveCatalogStarPoint star in _result.CatalogStarPositions)
        {
            Vector2 center = Transform(star.X, star.Y, scaleX, scaleY, offset);
            drawingSession.DrawCircle(center, radius, FieldStarColor, stroke);
        }
    }

    private void DrawDetectedStars(
        CanvasDrawingSession drawingSession,
        float scaleX,
        float scaleY,
        Vector2 offset,
        float stroke,
        float markerScale)
    {
        float outer = MathF.Max((float)_sourceWidth / 1300, 2.5f) * markerScale;
        float inner = outer / 3;
        foreach (SolveImagePoint star in _result.DetectedStarPositions)
        {
            Vector2 center = Transform(star.X, star.Y, scaleX, scaleY, offset);
            drawingSession.DrawLine(center.X - outer, center.Y, center.X - inner, center.Y, DetectedStarColor, stroke);
            drawingSession.DrawLine(center.X + inner, center.Y, center.X + outer, center.Y, DetectedStarColor, stroke);
            drawingSession.DrawLine(center.X, center.Y - outer, center.X, center.Y - inner, DetectedStarColor, stroke);
            drawingSession.DrawLine(center.X, center.Y + inner, center.X, center.Y + outer, DetectedStarColor, stroke);
        }
    }

    private void DrawFieldCenter(
        CanvasDrawingSession drawingSession,
        float scaleX,
        float scaleY,
        Vector2 offset,
        float stroke,
        float fontSize)
    {
        Vector2 center = Transform(_sourceWidth / 2, _sourceHeight / 2, scaleX, scaleY, offset);
        float radius = fontSize;
        float arm = radius * 1.7f;
        drawingSession.DrawCircle(center, radius, CenterColor, stroke);
        drawingSession.DrawLine(center.X - arm, center.Y, center.X - radius - 2, center.Y, CenterColor, stroke);
        drawingSession.DrawLine(center.X + radius + 2, center.Y, center.X + arm, center.Y, CenterColor, stroke);
        drawingSession.DrawLine(center.X, center.Y - arm, center.X, center.Y - radius - 2, CenterColor, stroke);
        drawingSession.DrawLine(center.X, center.Y + radius + 2, center.X, center.Y + arm, CenterColor, stroke);
    }

    private static bool ShouldDraw(SolveObjectPoint item, OverlayOptions options)
    {
        return item.Kind.ToLowerInvariant() switch
        {
            "star" or "double-star" or "identified-star" => options.ShowNamedStars,
            "transient" when item.NearCapture == false => options.ShowHistoricalTransients,
            "transient" => options.ShowTransients,
            "comet" or "asteroid" => options.ShowMinorBodies,
            _ => options.ShowDeepSky && !options.HiddenDeepSkyCatalogs.Contains(GetCatalog(item)),
        };
    }

    private static void DrawObject(
        CanvasDrawingSession drawingSession,
        SolveObjectPoint item,
        OverlayOptions options,
        float scaleX,
        float scaleY,
        Vector2 offset,
        float stroke,
        CanvasTextFormat? objectFormat,
        SolveLabelLayout? layout,
        float sourceFontSize,
        float fontSize,
        float markerScale)
    {
        Vector2 center = Transform(item.X, item.Y, scaleX, scaleY, offset);
        float minimum = layout is null ? sourceFontSize : 0;
        float major = MathF.Max((float)item.SemiMajorPixels, minimum);
        float minor = item.AngleDegrees is null ? major : MathF.Max((float)item.SemiMinorPixels, minimum);
        float radiusX = major * MathF.Abs(scaleX);
        float radiusY = minor * MathF.Abs(scaleY);
        bool drawOutline = options.ShowCatalogOutlines && item.Outlines.Length > 0;
        // Thin unresolved symbols only. Preserve the projected size and
        // position of extended objects and all catalog contours.
        if (layout is not null && !drawOutline && MathF.Max(radiusX, radiusY) <= 6)
        {
            if (!layout.TryMarker(center)) return;
            radiusX = radiusY = 5;
        }
        Color color = GetObjectColor(item);
        string kind = item.Kind.ToLowerInvariant();
        float labelOffset = radiusX + (layout is null ? 5 * markerScale : 6);

        if (kind is "star" or "double-star" or "identified-star")
        {
            DrawDiamond(drawingSession, center, radiusX, radiusY, color, stroke);
        }
        else if (kind is "comet" or "asteroid")
        {
            DrawDiamond(drawingSession, center, radiusX, radiusY, color, stroke);
            DrawMotionVector(drawingSession, item, center, color, stroke, scaleX, scaleY);
        }
        else if (kind == "transient")
        {
            DrawDiamond(drawingSession, center, radiusX, radiusY, color, stroke);
        }
        else
        {
            if (drawOutline)
            {
                foreach (SolveObjectOutline outline in item.Outlines)
                {
                    foreach (SolveObjectContour contour in outline.Contours)
                    {
                        var points = contour.Points
                            .Where(point => point.Length >= 2)
                            .Select(point => new Vector2((float)point[0], (float)point[1]))
                            .ToList();
                        DrawPolyline(
                            drawingSession,
                            points,
                            color,
                            stroke,
                            scaleX,
                            scaleY,
                            offset,
                            contour.Closed);
                    }
                }
            }
            else
            {
                DrawRotatedEllipse(
                    drawingSession,
                    center,
                    radiusX,
                    radiusY,
                    (float)(item.AngleDegrees ?? 0),
                    color,
                    stroke);
            }
        }

        if (objectFormat is not null && (layout is null || layout.Contains(center)))
        {
            OverlayLabel.Draw(
                drawingSession,
                item.DisplayName,
                center + new Vector2(labelOffset, -(fontSize * 0.6f)),
                color, LabelShadowColor, objectFormat, placement: layout, leftAnchor: center.X - labelOffset);
        }
    }

    private static void DrawMotionVector(
        CanvasDrawingSession drawingSession,
        SolveObjectPoint item,
        Vector2 center,
        Color color,
        float stroke,
        float scaleX,
        float scaleY)
    {
        if (item.DirectionImageAngleDegrees is not double angle)
        {
            return;
        }

        double radians = angle * Math.PI / 180;
        float sourceLength = Math.Clamp((float)(item.MotionArcsecPerHour ?? 0) * 0.4f, 10, 28);
        Vector2 direction = new((float)Math.Cos(radians), (float)Math.Sin(radians));
        Vector2 scaledDirection = new(direction.X * MathF.Abs(scaleX), direction.Y * MathF.Abs(scaleY));
        Vector2 end = center + (scaledDirection * sourceLength);
        drawingSession.DrawLine(center, end, color, stroke);
        Vector2 side = new(-direction.Y, direction.X);
        Vector2 scaledSide = new(side.X * MathF.Abs(scaleX), side.Y * MathF.Abs(scaleY));
        drawingSession.DrawLine(end, end - (scaledDirection * 5) + (scaledSide * 3), color, stroke);
        drawingSession.DrawLine(end, end - (scaledDirection * 5) - (scaledSide * 3), color, stroke);
    }

    private static void DrawDiamond(
        CanvasDrawingSession drawingSession,
        Vector2 center,
        float radiusX,
        float radiusY,
        Color color,
        float stroke)
    {
        Vector2 top = center + new Vector2(0, -radiusY);
        Vector2 right = center + new Vector2(radiusX, 0);
        Vector2 bottom = center + new Vector2(0, radiusY);
        Vector2 left = center + new Vector2(-radiusX, 0);
        drawingSession.DrawLine(top, right, color, stroke);
        drawingSession.DrawLine(right, bottom, color, stroke);
        drawingSession.DrawLine(bottom, left, color, stroke);
        drawingSession.DrawLine(left, top, color, stroke);
    }

    private static void DrawRotatedEllipse(
        CanvasDrawingSession drawingSession,
        Vector2 center,
        float radiusX,
        float radiusY,
        float angleDegrees,
        Color color,
        float stroke)
    {
        const int segments = 48;
        double angle = angleDegrees * Math.PI / 180;
        float cosAngle = (float)Math.Cos(angle);
        float sinAngle = (float)Math.Sin(angle);
        Vector2? previous = null;
        Vector2 first = default;
        for (int index = 0; index <= segments; index++)
        {
            double phase = index * Math.PI * 2 / segments;
            float x = radiusX * (float)Math.Cos(phase);
            float y = radiusY * (float)Math.Sin(phase);
            Vector2 point = center + new Vector2(
                (x * cosAngle) - (y * sinAngle),
                (x * sinAngle) + (y * cosAngle));
            if (index == 0)
            {
                first = point;
            }
            if (previous is Vector2 previousPoint)
            {
                drawingSession.DrawLine(previousPoint, point, color, stroke);
            }
            previous = point;
        }
        if (previous is Vector2 last)
        {
            drawingSession.DrawLine(last, first, color, stroke);
        }
    }

    private static void DrawPolyline(
        CanvasDrawingSession drawingSession,
        IReadOnlyList<Vector2> points,
        Color color,
        float stroke,
        float scaleX,
        float scaleY,
        Vector2 offset,
        bool closed)
    {
        if (points.Count < 2)
        {
            return;
        }

        Vector2 first = Transform(points[0], scaleX, scaleY, offset);
        Vector2 previous = first;
        for (int index = 1; index < points.Count; index++)
        {
            Vector2 current = Transform(points[index], scaleX, scaleY, offset);
            drawingSession.DrawLine(previous, current, color, stroke);
            previous = current;
        }
        if (closed)
        {
            drawingSession.DrawLine(previous, first, color, stroke);
        }
    }

    private List<GridLine> BuildCoordinateGrid()
    {
        if (!TryGetWorldBounds(out WorldBounds bounds))
        {
            return [];
        }

        double raRange = bounds.MaximumRa - bounds.MinimumRa;
        double decRange = bounds.MaximumDec - bounds.MinimumDec;
        double raStep = ChooseGridStep(raRange);
        double decStep = ChooseGridStep(decRange);
        var lines = new List<GridLine>();

        double firstRa = Math.Ceiling(bounds.MinimumRa / raStep) * raStep;
        for (double ra = firstRa; ra <= bounds.MaximumRa + (raStep * 0.25); ra += raStep)
        {
            var points = new List<Vector2>();
            for (int index = 0; index <= GridSamples; index++)
            {
                double dec = bounds.MinimumDec + (decRange * index / GridSamples);
                if (TryWorldToPixel(NormalizeRa(ra), dec, out Vector2 point) && IsNearImage(point))
                {
                    points.Add(point);
                }
            }
            if (points.Count >= 2)
            {
                lines.Add(new GridLine(points, FormatRa(ra)));
            }
        }

        double firstDec = Math.Ceiling(bounds.MinimumDec / decStep) * decStep;
        for (double dec = firstDec; dec <= bounds.MaximumDec + (decStep * 0.25); dec += decStep)
        {
            var points = new List<Vector2>();
            for (int index = 0; index <= GridSamples; index++)
            {
                double ra = bounds.MinimumRa + (raRange * index / GridSamples);
                if (TryWorldToPixel(NormalizeRa(ra), dec, out Vector2 point) && IsNearImage(point))
                {
                    points.Add(point);
                }
            }
            if (points.Count >= 2)
            {
                lines.Add(new GridLine(points, FormatDec(dec)));
            }
        }

        return lines;
    }

    private bool TryGetWorldBounds(out WorldBounds bounds)
    {
        var ras = new List<double>();
        var decs = new List<double>();
        for (int row = 0; row <= 8; row++)
        {
            for (int column = 0; column <= 8; column++)
            {
                double x = _sourceWidth * column / 8;
                double y = _sourceHeight * row / 8;
                if (TryPixelToWorld(x, y, out double ra, out double dec))
                {
                    ras.Add(UnwrapRa(ra, _result.CenterRaDegrees));
                    decs.Add(dec);
                }
            }
        }

        if (ras.Count == 0)
        {
            bounds = default;
            return false;
        }

        bounds = new WorldBounds(ras.Min(), ras.Max(), decs.Min(), decs.Max());
        return true;
    }

    private bool TryPixelToWorld(double x, double y, out double ra, out double dec)
    {
        WcsResult wcs = _result.Wcs;
        if (wcs.Crval.Length < 2 || wcs.Crpix.Length < 2 || wcs.Cd.Length < 2 ||
            wcs.Cd[0].Length < 2 || wcs.Cd[1].Length < 2)
        {
            ra = 0;
            dec = 0;
            return false;
        }

        double dx = x - wcs.Crpix[0];
        double dy = y - wcs.Crpix[1];
        if (wcs.Sip is { } forwardSip)
        {
            (double correctionX, double correctionY) = EvaluateSip(
                forwardSip.A,
                forwardSip.B,
                forwardSip.Order,
                minimumTotal: 2,
                dx,
                dy);
            dx += correctionX;
            dy += correctionY;
        }
        double xi = ((wcs.Cd[0][0] * dx) + (wcs.Cd[0][1] * dy)) * Math.PI / 180;
        double eta = ((wcs.Cd[1][0] * dx) + (wcs.Cd[1][1] * dy)) * Math.PI / 180;
        double ra0 = wcs.Crval[0] * Math.PI / 180;
        double dec0 = wcs.Crval[1] * Math.PI / 180;
        double denominator = Math.Cos(dec0) - (eta * Math.Sin(dec0));
        double raRadians = ra0 + Math.Atan2(xi, denominator);
        double decRadians = Math.Atan2(
            Math.Sin(dec0) + (eta * Math.Cos(dec0)),
            Math.Sqrt((denominator * denominator) + (xi * xi)));
        ra = NormalizeRa(raRadians * 180 / Math.PI);
        dec = decRadians * 180 / Math.PI;
        return double.IsFinite(ra) && double.IsFinite(dec);
    }

    private bool TryWorldToPixel(double ra, double dec, out Vector2 point)
    {
        WcsResult wcs = _result.Wcs;
        if (wcs.Crval.Length < 2 || wcs.Crpix.Length < 2 || wcs.Cd.Length < 2 ||
            wcs.Cd[0].Length < 2 || wcs.Cd[1].Length < 2)
        {
            point = default;
            return false;
        }

        double raRadians = ra * Math.PI / 180;
        double decRadians = dec * Math.PI / 180;
        double ra0 = wcs.Crval[0] * Math.PI / 180;
        double dec0 = wcs.Crval[1] * Math.PI / 180;
        double deltaRa = Math.IEEERemainder(raRadians - ra0, Math.PI * 2);
        double cosc = (Math.Sin(dec0) * Math.Sin(decRadians)) +
            (Math.Cos(dec0) * Math.Cos(decRadians) * Math.Cos(deltaRa));
        if (cosc <= 0)
        {
            point = default;
            return false;
        }

        double xi = Math.Cos(decRadians) * Math.Sin(deltaRa) / cosc;
        double eta = ((Math.Cos(dec0) * Math.Sin(decRadians)) -
            (Math.Sin(dec0) * Math.Cos(decRadians) * Math.Cos(deltaRa))) / cosc;
        xi *= 180 / Math.PI;
        eta *= 180 / Math.PI;

        double determinant = (wcs.Cd[0][0] * wcs.Cd[1][1]) -
            (wcs.Cd[0][1] * wcs.Cd[1][0]);
        if (Math.Abs(determinant) < 1e-16)
        {
            point = default;
            return false;
        }

        double dx = ((wcs.Cd[1][1] * xi) - (wcs.Cd[0][1] * eta)) / determinant;
        double dy = ((-wcs.Cd[1][0] * xi) + (wcs.Cd[0][0] * eta)) / determinant;
        if (wcs.Sip is { } inverseSip)
        {
            (double correctionX, double correctionY) = EvaluateSip(
                inverseSip.Ap,
                inverseSip.Bp,
                inverseSip.Order,
                minimumTotal: 0,
                dx,
                dy);
            dx += correctionX;
            dy += correctionY;
        }
        double x = dx + wcs.Crpix[0];
        double y = dy + wcs.Crpix[1];
        point = new Vector2((float)x, (float)y);
        return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }

    private static (double X, double Y) EvaluateSip(
        IReadOnlyList<double> xCoefficients,
        IReadOnlyList<double> yCoefficients,
        int order,
        int minimumTotal,
        double x,
        double y)
    {
        double correctionX = 0;
        double correctionY = 0;
        int index = 0;
        for (int p = 0; p <= order; p++)
        {
            for (int q = 0; q <= order - p; q++)
            {
                if (p + q < minimumTotal)
                {
                    continue;
                }

                double monomial = Math.Pow(x, p) * Math.Pow(y, q);
                correctionX += GetCoefficient(xCoefficients, index) * monomial;
                correctionY += GetCoefficient(yCoefficients, index) * monomial;
                index++;
            }
        }

        return (correctionX, correctionY);
    }

    private static double GetCoefficient(IReadOnlyList<double> coefficients, int index) =>
        index < coefficients.Count ? coefficients[index] : 0;

    private bool IsNearImage(Vector2 point) =>
        point.X >= -(_sourceWidth * 0.1) &&
        point.X <= _sourceWidth * 1.1 &&
        point.Y >= -(_sourceHeight * 0.1) &&
        point.Y <= _sourceHeight * 1.1;

    private static double ChooseGridStep(double range)
    {
        double target = Math.Max(range / 5, GridStepsDegrees[0]);
        return GridStepsDegrees.FirstOrDefault(step => step >= target, GridStepsDegrees[^1]);
    }

    private static string FormatRa(double degrees)
    {
        double totalHours = NormalizeRa(degrees) / 15;
        int hours = (int)Math.Floor(totalHours);
        int minutes = (int)Math.Floor((totalHours - hours) * 60);
        return string.Create(CultureInfo.InvariantCulture, $"{hours:00}h {minutes:00}m");
    }

    private static string FormatDec(double degrees)
    {
        string sign = degrees < 0 ? "\u2212" : "+";
        double absolute = Math.Abs(degrees);
        int wholeDegrees = (int)Math.Floor(absolute);
        int minutes = (int)Math.Floor((absolute - wholeDegrees) * 60);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{sign}{wholeDegrees:00}\u00B0 {minutes:00}\u2032");
    }

    private static double NormalizeRa(double value)
    {
        value %= 360;
        return value < 0 ? value + 360 : value;
    }

    private static double UnwrapRa(double value, double reference)
    {
        double difference = Math.IEEERemainder(value - reference, 360);
        return reference + difference;
    }

    private static Vector2 Transform(
        double x,
        double y,
        float scaleX,
        float scaleY,
        Vector2 offset) =>
        new(((float)x * scaleX) + offset.X, ((float)y * scaleY) + offset.Y);

    private static Vector2 Transform(
        Vector2 point,
        float scaleX,
        float scaleY,
        Vector2 offset) =>
        new((point.X * scaleX) + offset.X, (point.Y * scaleY) + offset.Y);

    private static DeepSkyCatalog GetCatalog(SolveObjectPoint item)
    {
        string source = $"{item.CatalogSource} {item.Source} {item.Name}".ToUpperInvariant();
        if (source.Contains("MESSIER", StringComparison.Ordinal) || StartsWithCatalog(item.Name, "M"))
        {
            return DeepSkyCatalog.Messier;
        }
        if (source.Contains("NGC", StringComparison.Ordinal) || StartsWithCatalog(item.Name, "NGC"))
        {
            return DeepSkyCatalog.Ngc;
        }
        if (source.Contains("SHARPLESS", StringComparison.Ordinal) ||
            source.Contains("VDB", StringComparison.Ordinal) ||
            StartsWithCatalog(item.Name, "SH2"))
        {
            return DeepSkyCatalog.SharplessVdb;
        }
        if (source.Contains("LBN", StringComparison.Ordinal))
        {
            return DeepSkyCatalog.Lbn;
        }
        if (source.Contains("CED", StringComparison.Ordinal))
        {
            return DeepSkyCatalog.Cederblad;
        }
        if (source.Contains("BARNARD", StringComparison.Ordinal) ||
            source.Contains("LDN", StringComparison.Ordinal))
        {
            return DeepSkyCatalog.DarkNebulae;
        }
        if (source.Contains("SNR", StringComparison.Ordinal) ||
            source.Contains("GREEN", StringComparison.Ordinal))
        {
            return DeepSkyCatalog.SupernovaRemnants;
        }
        if (source.Contains("UGC", StringComparison.Ordinal))
        {
            return DeepSkyCatalog.Ugc;
        }
        if (source.Contains("PGC", StringComparison.Ordinal))
        {
            return DeepSkyCatalog.Pgc;
        }
        if (source.Contains("IC", StringComparison.Ordinal) || StartsWithCatalog(item.Name, "IC"))
        {
            return DeepSkyCatalog.Ic;
        }
        return DeepSkyCatalog.Other;
    }

    private static bool StartsWithCatalog(string name, string prefix) =>
        name.StartsWith(prefix + " ", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase) ||
        (prefix.Length > 1 && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static Color GetObjectColor(SolveObjectPoint item)
    {
        return item.Kind.ToLowerInvariant() switch
        {
            "star" or "double-star" or "identified-star" => NamedStarColor,
            "transient" => TransientColor,
            "comet" => CometColor,
            "asteroid" => AsteroidColor,
            _ => GetCatalog(item) switch
            {
                DeepSkyCatalog.Messier => ColorFromHex(0xF2CA72),
                DeepSkyCatalog.Ngc => ColorFromHex(0x55CFFF),
                DeepSkyCatalog.Ic => ColorFromHex(0x72DFB9),
                DeepSkyCatalog.SharplessVdb => ColorFromHex(0xEE9A78),
                DeepSkyCatalog.Lbn => ColorFromHex(0xA2D96F),
                DeepSkyCatalog.Cederblad => ColorFromHex(0x70D7D0),
                DeepSkyCatalog.DarkNebulae => ColorFromHex(0xB4A3F0),
                DeepSkyCatalog.SupernovaRemnants => ColorFromHex(0xF18782),
                DeepSkyCatalog.Ugc => ColorFromHex(0x79AFF5),
                DeepSkyCatalog.Pgc => ColorFromHex(0xA1AED8),
                _ => ColorFromHex(0xC1D1D3),
            },
        };
    }

    private static Color ColorFromHex(uint rgb, byte alpha = 255) => Color.FromArgb(
        alpha,
        (byte)((rgb >> 16) & 0xFF),
        (byte)((rgb >> 8) & 0xFF),
        (byte)(rgb & 0xFF));

    private sealed record GridLine(IReadOnlyList<Vector2> Points, string Label);

    private readonly record struct WorldBounds(
        double MinimumRa,
        double MaximumRa,
        double MinimumDec,
        double MaximumDec);
}
