using SkiaSharp;
using WallIServer.Boards;

namespace WallIServer.Widgets.Weather;

/// <summary>
/// Draws the weather like the middle column of <c>samples/make_dashboard.html</c>. Numbers in here are pixels
/// of that sample; they are multiplied by the scale of the layout.
/// </summary>
public static class WeatherDrawing
{
    private static readonly SKColor Black = SKColors.Black;
    private static readonly SKColor DarkGrey = new(85, 85, 85);
    private static readonly SKColor LightGrey = new(170, 170, 170);

    private const float AsOfHeight = 12;
    /// <summary>Free space at the left and right of a part.</summary>
    private const float Margin = 5;
    /// <summary>Height of digits and capitals, as a share of the font size.</summary>
    private const float CapHeight = 0.714f;

    /// <param name="asOf">Shown below the parts, for weather that is getting old.</param>
    public static void Draw(SKCanvas canvas, SKRect box, WeatherView view, IReadOnlyList<WeatherPart> parts, string? asOf)
    {
        var (scale, placed) = WeatherLayout.Arrange(parts, box);
        if (placed.Count == 0) return;
        if (asOf is not null)
        {
            float bottom = box.Bottom;
            box.Bottom -= AsOfHeight * scale;
            float before = scale;
            (scale, placed) = WeatherLayout.Arrange(parts, box);
            scale = Math.Min(scale, before); // with a part less it could grow, but the strip doesn't
            Text(canvas, asOf, box.Right - Margin * scale, bottom - 3 * scale, 9 * scale, DarkGrey,
                align: SKTextAlign.Right, maxWidth: box.Width - 2 * Margin * scale);
        }

        for (int i = 0; i < placed.Count; i++)
        {
            var (part, place, compact) = placed[i];
            switch (part)
            {
                case WeatherPart.Now:
                    DrawNow(canvas, place, scale, view, compact);
                    break;
                case WeatherPart.Details:
                    DrawDetails(canvas, place, scale, view);
                    break;
                case WeatherPart.Hours:
                    DrawHours(canvas, place, scale, view.Hours);
                    break;
                case WeatherPart.Forecast:
                    // As in the sample, only the forecast is set apart, and only from a part above it.
                    if (i > 0 && placed[i - 1].Box.Left == place.Left)
                        HorizontalLine(canvas, place.Left + 3 * scale, place.Right - 3 * scale, place.Top, scale, LightGrey);
                    DrawForecast(canvas, place, scale, view.Days);
                    break;
            }
        }
    }

    /// <summary>One line in the middle of the box, instead of the weather.</summary>
    public static void DrawMessage(SKCanvas canvas, SKRect box, string message)
    {
        float size = Math.Min(15, box.Height * 0.7f);
        Text(canvas, message, box.MidX, box.MidY + size * CapHeight / 2, size, Black,
            align: SKTextAlign.Center, maxWidth: box.Width * 0.9f);
    }

    private static void DrawNow(SKCanvas canvas, SKRect box, float scale, WeatherView view, bool compact)
    {
        float left = box.MidX - (compact ? WeatherLayout.CompactWidth : WeatherLayout.PartWidth) / 2 * scale;
        float top = box.MidY - 36 * scale;
        WeatherIcons.Draw(canvas, view.Icon, left + 36 * scale, top + 38 * scale, scale);

        // A smaller font keeps the middle of the digits in place.
        const float Spacing = -2 / 62f;
        float size = FittingSize(view.Temperature, 62 * scale, bold: true, Spacing, (compact ? 72 : 82) * scale);
        Text(canvas, view.Temperature, left + 76 * scale, top + 42 * scale + size * CapHeight / 2, size, Black, bold: true, spacing: Spacing);
        if (compact) return;

        float x = left + 165 * scale, width = 122 * scale;
        Text(canvas, view.Description, x, top + 24 * scale, 15 * scale, Black, bold: true, maxWidth: width);
        Text(canvas, $"Feels like {view.FeelsLike}", x, top + 42 * scale, 12 * scale, DarkGrey, maxWidth: width);
        Text(canvas, $"H {view.High}   L {view.Low}", x, top + 60 * scale, 12 * scale, Black, bold: true, maxWidth: width);
    }

    /// <summary>The facts are spread over the width with equal gaps, whatever their lengths.</summary>
    private static void DrawDetails(SKCanvas canvas, SKRect box, float scale, WeatherView view)
    {
        (string Label, string Value)[] facts =
            [("WIND", view.Wind), ("HUM", view.Humidity), (view.PressureUnit, view.Pressure), ("UV", view.Uv)];
        float labelSize = 9 * scale, valueSize = 12 * scale, space = 4 * scale, smallestGap = 8 * scale;
        float WidthOf((string Label, string Value) fact) =>
            Width(fact.Label, labelSize, bold: true) + space + Width(fact.Value, valueSize, bold: true);

        float free = box.Width - 2 * Margin * scale;
        float shrink = Math.Min(1, (free - smallestGap * (facts.Length - 1)) / facts.Sum(WidthOf));
        labelSize *= shrink;
        valueSize *= shrink;
        space *= shrink;
        float gap = (free - facts.Sum(WidthOf)) / (facts.Length - 1);

        float x = box.Left + Margin * scale, y = box.MidY + 4 * scale;
        foreach (var fact in facts)
        {
            Text(canvas, fact.Label, x, y, labelSize, DarkGrey, bold: true);
            Text(canvas, fact.Value, x + Width(fact.Label, labelSize, bold: true) + space, y, valueSize, Black, bold: true);
            x += WidthOf(fact) + gap;
        }
    }

    private static void DrawHours(SKCanvas canvas, SKRect box, float scale, IReadOnlyList<ForecastHour> hours)
    {
        // The title has its own row: the first hours can be the warmest.
        Text(canvas, "NEXT 12 H", box.Left + Margin * scale, box.Top + 8.5f * scale, 9 * scale, DarkGrey, bold: true);
        float left = box.Left + 20 * scale, right = box.Right - 20 * scale;
        float top = box.Top + 25 * scale, bottom = MathF.Round(box.Bottom - 14 * scale);
        float step = (right - left) / (WeatherView.HourCount - 1);

        float barWidth = MathF.Round(step * 0.6f);
        for (int i = 0; i < hours.Count; i++)
        {
            if (hours[i].RainChance is not { } chance) continue;
            float barLeft = MathF.Round(left + i * step - barWidth / 2);
            Rectangle(canvas, barLeft, MathF.Round(bottom - (bottom - top) * chance / 100), barLeft + barWidth, bottom, LightGrey);
        }
        HorizontalLine(canvas, left - 10 * scale, right + 10 * scale, bottom, scale, DarkGrey);
        if (hours.Count == 0) return;

        var points = Points(hours, left, step, top, bottom);
        using var line = new SKPaint
        {
            Color = Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f * scale, StrokeJoin = SKStrokeJoin.Round,
        };
        for (int i = 1; i < points.Length; i++) canvas.DrawLine(points[i - 1], points[i], line);
        using var edge = new SKPaint { Color = Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * scale };
        for (int i = 0; i < points.Length; i++)
        {
            using var fill = new SKPaint { Color = i == 0 ? Black : SKColors.White, IsAntialias = true };
            canvas.DrawCircle(points[i], 3 * scale, fill);
            canvas.DrawCircle(points[i], 3 * scale, edge);
        }

        int last = hours.Count - 1;
        for (int i = 0; i <= last; i++)
        {
            if (i != last && (i % 3 != 0 || i == last - 1)) continue; // every third and the last, but no neighbours
            float halfWidth = Width(hours[i].Temperature, 10 * scale, bold: true) / 2;
            Text(canvas, hours[i].Temperature, points[i].X, LabelBottom(points, i, halfWidth, scale), 10 * scale, Black,
                bold: true, align: SKTextAlign.Center);
            Text(canvas, hours[i].Label, points[i].X, bottom + 12 * scale, 9 * scale, DarkGrey, align: SKTextAlign.Center);
        }
    }

    /// <summary>The chart covers the lowest to the highest temperature, but at least 4 °C.</summary>
    private static SKPoint[] Points(IReadOnlyList<ForecastHour> hours, float left, float step, float top, float bottom)
    {
        double lowest = hours.Min(h => h.Celsius), highest = hours.Max(h => h.Celsius);
        double span = Math.Max(4, highest - lowest);
        double floor = (lowest + highest - span) / 2;
        return [.. hours.Select((h, i) => new SKPoint(left + i * step, bottom - (float)((h.Celsius - floor) / span) * (bottom - top)))];
    }

    /// <summary>Above the point, and above the line where it rises steeply beside the point.</summary>
    private static float LabelBottom(SKPoint[] points, int index, float halfWidth, float scale)
    {
        var point = points[index];
        float y = point.Y - 7 * scale;
        foreach (int other in (int[])[index - 1, index + 1])
        {
            if (other < 0 || other >= points.Length) continue;
            float reach = Math.Min(1, halfWidth / Math.Abs(points[other].X - point.X));
            y = Math.Min(y, point.Y + (points[other].Y - point.Y) * reach - 3 * scale);
        }
        return y;
    }

    private static void DrawForecast(SKCanvas canvas, SKRect box, float scale, IReadOnlyList<ForecastDay> days)
    {
        float top = box.MidY - 40 * scale, width = box.Width / WeatherView.DayCount;
        float textWidth = Math.Min(width / 2, WeatherLayout.PartWidth / WeatherView.DayCount / 2 * scale) - 5 * scale;
        for (int i = 0; i < days.Count; i++)
        {
            var day = days[i];
            float x = box.Left + (i + 0.5f) * width;
            Text(canvas, day.Name, x, top + 16 * scale, 10 * scale, Black, bold: true, align: SKTextAlign.Center, spacing: 0.1f);
            WeatherIcons.Draw(canvas, day.Icon, x, top + 37 * scale, (day.Icon == WeatherIcon.Sun ? 0.5f : 0.45f) * scale);
            Text(canvas, day.High, x - 3 * scale, top + 72 * scale, 14 * scale, Black, bold: true, align: SKTextAlign.Right, maxWidth: textWidth);
            Text(canvas, day.Low, x + 3 * scale, top + 72 * scale, 14 * scale, DarkGrey, maxWidth: textWidth);
        }
    }

    /// <summary>Text on the baseline y. Text wider than <paramref name="maxWidth"/> gets a smaller font.</summary>
    /// <param name="spacing">Extra space between letters, as a share of the font size.</param>
    private static void Text(SKCanvas canvas, string text, float x, float y, float size, SKColor color, bool bold = false,
        SKTextAlign align = SKTextAlign.Left, float spacing = 0, float maxWidth = float.PositiveInfinity)
    {
        size = FittingSize(text, size, bold, spacing, maxWidth);
        using var font = Font(size, bold);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        x -= align switch { SKTextAlign.Center => 0.5f, SKTextAlign.Right => 1f, _ => 0f } * Width(text, size, bold, spacing);
        y = MathF.Round(y); // sharper letters
        if (spacing == 0)
        {
            canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
            return;
        }
        foreach (char letter in text)
        {
            canvas.DrawText(letter.ToString(), x, y, SKTextAlign.Left, font, paint);
            x += font.MeasureText(letter.ToString()) + spacing * size;
        }
    }

    private static float FittingSize(string text, float size, bool bold, float spacing, float maxWidth) =>
        size * Math.Min(1, maxWidth / Width(text, size, bold, spacing));

    private static float Width(string text, float size, bool bold, float spacing = 0)
    {
        using var font = Font(size, bold);
        return font.MeasureText(text) + spacing * size * (text.Length - 1);
    }

    private static SKFont Font(float size, bool bold) => new(bold ? BoardFonts.Bold : BoardFonts.Regular, size)
    {
        Edging = SKFontEdging.Antialias,
        Subpixel = true,
    };

    /// <summary>On whole pixels, so that it doesn't fade into the next lighter grey.</summary>
    private static void HorizontalLine(SKCanvas canvas, float left, float right, float y, float scale, SKColor color)
    {
        y = MathF.Round(y);
        Rectangle(canvas, MathF.Round(left), y, MathF.Round(right), y + Math.Max(1, MathF.Round(scale)), color);
    }

    private static void Rectangle(SKCanvas canvas, float left, float top, float right, float bottom, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = false };
        canvas.DrawRect(new SKRect(left, top, right, bottom), paint);
    }
}
