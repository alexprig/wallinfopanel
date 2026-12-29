using SkiaSharp;

namespace WallIServer.Widgets.Signal;

/// <summary>
/// The two symbols, as large as they fit into the middle of the box. Filled parts are solid, the others thin
/// outlines, and without a value (null) a line crosses them. Hard edges only, for the fast refresh.
/// </summary>
internal static class SignalDrawing
{
    public const int Bars = 5;
    /// <summary>A dot and 3 arcs.</summary>
    public const int FanParts = 4;

    // The fan, as shares of its radius.
    private const float DotRadius = 0.14f, Gap = 0.11f, ArcWidth = (1 - DotRadius - 3 * Gap) / 3;
    private const float HalfAngle = 48; // degrees, from straight up

    public static void DrawFan(SKCanvas canvas, SKRect box, int? filled, SKColor color)
    {
        var area = WithoutMargin(box);
        float halfWidth = MathF.Sin(HalfAngle * MathF.PI / 180);
        float radius = Math.Min(area.Width / (2 * halfWidth), area.Height / (1 + DotRadius));
        var symbol = Centred(area, 2 * halfWidth * radius, (1 + DotRadius) * radius);
        var centre = new SKPoint(symbol.MidX, symbol.Top + radius);

        for (int i = 0; i < FanParts; i++)
        {
            using var part = new SKPathBuilder();
            if (i == 0) part.AddCircle(centre.X, centre.Y, DotRadius * radius);
            else
            {
                float inner = (DotRadius + i * Gap + (i - 1) * ArcWidth) * radius, outer = inner + ArcWidth * radius;
                part.ArcTo(Around(centre, outer), -90 - HalfAngle, 2 * HalfAngle, forceMoveTo: true);
                part.ArcTo(Around(centre, inner), -90 + HalfAngle, -2 * HalfAngle, forceMoveTo: false);
                part.Close();
            }
            DrawPart(canvas, part.Detach(), i < filled, LineWidth(symbol), color);
        }
        if (filled is null) CrossOut(canvas, symbol, color);
    }

    public static void DrawBars(SKCanvas canvas, SKRect box, int? filled, SKColor color)
    {
        var area = WithoutMargin(box);
        // Whole pixels, so that all bars and gaps are equally wide. A gap is half a bar.
        float width = Math.Min(area.Width, area.Height * 1.2f);
        int gap = Math.Max(1, (int)(width / 14)), bar = Math.Max(1, (int)((width - (Bars - 1) * gap) / Bars));
        int used = Bars * bar + (Bars - 1) * gap;
        var symbol = Centred(area, used, MathF.Round(Math.Min(area.Height, used / 1.2f)));
        float left = MathF.Round(symbol.Left), bottom = MathF.Round(symbol.Bottom);

        for (int i = 0; i < Bars; i++)
        {
            float x = left + i * (bar + gap), height = Math.Max(1, MathF.Round(symbol.Height * (i + 1) / Bars));
            using var part = new SKPathBuilder();
            part.AddRect(new SKRect(x, bottom - height, x + bar, bottom));
            DrawPart(canvas, part.Detach(), i < filled, LineWidth(symbol), color);
        }
        if (filled is null) CrossOut(canvas, symbol, color);
    }

    private static void DrawPart(SKCanvas canvas, SKPath shape, bool filled, int lineWidth, SKColor color)
    {
        using var path = shape;
        using var paint = new SKPaint { Color = color, IsAntialias = false };
        // In whole pixels: an outline drawn as a line would have gaps and not match the filled part.
        using var pixels = new SKRegion();
        using var limits = new SKRegion(SKRectI.Inflate(SKRectI.Ceiling(path.Bounds), 1, 1));
        pixels.SetPath(path, limits);
        if (!filled)
        {
            using var inside = new SKRegion(pixels);
            foreach (var (x, y) in new[] { (lineWidth, 0), (-lineWidth, 0), (0, lineWidth), (0, -lineWidth) })
            {
                using var moved = new SKRegion(pixels);
                moved.Translate(x, y);
                inside.Op(moved, SKRegionOperation.Intersect);
            }
            pixels.Op(inside, SKRegionOperation.Difference);
        }
        canvas.DrawRegion(pixels, paint);
    }

    private static void CrossOut(SKCanvas canvas, SKRect symbol, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = false, StrokeWidth = 2 * LineWidth(symbol) };
        canvas.DrawLine(symbol.Left, symbol.Bottom, symbol.Right, symbol.Top, paint);
    }

    private static int LineWidth(SKRect symbol) => Math.Max(1, (int)MathF.Round(symbol.Height / 60));

    private static SKRect WithoutMargin(SKRect box)
    {
        float margin = MathF.Floor(Math.Min(box.Width, box.Height) * 0.06f);
        return SKRect.Inflate(box, -margin, -margin);
    }

    private static SKRect Centred(SKRect area, float width, float height) =>
        SKRect.Create(area.MidX - width / 2, area.MidY - height / 2, width, height);

    private static SKRect Around(SKPoint centre, float radius) =>
        new(centre.X - radius, centre.Y - radius, centre.X + radius, centre.Y + radius);
}
