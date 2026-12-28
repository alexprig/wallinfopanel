using SkiaSharp;

namespace WallIServer.Widgets.Weather;

public enum WeatherIcon { Sun, Moon, SunAndCloud, MoonAndCloud, Cloudy, Fog, Rain, Snow, Lightning }

/// <summary>What the WMO weather codes mean.</summary>
public static class WeatherCodes
{
    public static (string Text, WeatherIcon Icon) Describe(int code, bool isDay) => code switch
    {
        0 => ("Clear", isDay ? WeatherIcon.Sun : WeatherIcon.Moon),
        1 => ("Mostly clear", isDay ? WeatherIcon.Sun : WeatherIcon.Moon),
        2 => ("Partly cloudy", isDay ? WeatherIcon.SunAndCloud : WeatherIcon.MoonAndCloud),
        3 => ("Cloudy", WeatherIcon.Cloudy),
        45 or 48 => ("Fog", WeatherIcon.Fog),
        51 or 53 or 55 => ("Drizzle", WeatherIcon.Rain),
        56 or 57 => ("Freezing drizzle", WeatherIcon.Rain),
        61 => ("Light rain", WeatherIcon.Rain),
        63 => ("Rain", WeatherIcon.Rain),
        65 => ("Heavy rain", WeatherIcon.Rain),
        66 or 67 => ("Freezing rain", WeatherIcon.Rain),
        71 => ("Light snow", WeatherIcon.Snow),
        73 => ("Snow", WeatherIcon.Snow),
        75 => ("Heavy snow", WeatherIcon.Snow),
        77 => ("Snow grains", WeatherIcon.Snow),
        80 or 81 => ("Showers", WeatherIcon.Rain),
        82 => ("Heavy showers", WeatherIcon.Rain),
        85 or 86 => ("Snow showers", WeatherIcon.Snow),
        95 => ("Thunderstorm", WeatherIcon.Lightning),
        96 or 99 => ("Thunderstorm, hail", WeatherIcon.Lightning),
        _ => ("Unknown", WeatherIcon.Cloudy),
    };
}

/// <summary>
/// Draws the weather icons of the sample dashboard. x and y are the middle; at size 1 an icon is about 64 px wide.
/// </summary>
public static class WeatherIcons
{
    private static readonly SKColor LightGrey = new(170, 170, 170);

    /// <summary>The circles that make up a cloud: middle and radius.</summary>
    private static readonly (float X, float Y, float R)[] Puffs = [(-14, 4, 11), (0, -6, 15), (15, 2, 12), (-4, 6, 12), (8, 8, 11)];

    public static void Draw(SKCanvas canvas, WeatherIcon icon, float x, float y, float size)
    {
        switch (icon)
        {
            case WeatherIcon.Sun:
                Sun(canvas, x, y, size);
                break;
            case WeatherIcon.Moon:
                Moon(canvas, x, y, size);
                break;
            case WeatherIcon.SunAndCloud:
                Sun(canvas, x - 10 * size, y - 10 * size, size * 0.85f);
                Cloud(canvas, x + 6 * size, y + 6 * size, size * 0.9f, SKColors.White);
                break;
            case WeatherIcon.MoonAndCloud:
                Moon(canvas, x - 10 * size, y - 12 * size, size * 0.85f);
                Cloud(canvas, x + 6 * size, y + 6 * size, size * 0.9f, SKColors.White);
                break;
            case WeatherIcon.Cloudy:
                Cloud(canvas, x + 8 * size, y - 6 * size, size * 0.7f, LightGrey);
                Cloud(canvas, x - 2 * size, y + 4 * size, size, SKColors.White);
                break;
            case WeatherIcon.Fog:
                Cloud(canvas, x, y - 8 * size, size, SKColors.White);
                Line(canvas, x - 24 * size, y + 20 * size, x + 24 * size, y + 20 * size, size);
                Line(canvas, x - 16 * size, y + 28 * size, x + 16 * size, y + 28 * size, size);
                break;
            case WeatherIcon.Rain:
                Cloud(canvas, x, y - 4 * size, size, LightGrey);
                foreach (int dx in (int[])[-10, 0, 10])
                    Line(canvas, x + dx * size, y + 22 * size, x + (dx - 4) * size, y + 32 * size, size);
                break;
            case WeatherIcon.Snow:
                Cloud(canvas, x, y - 4 * size, size, LightGrey);
                foreach (var (dx, dy) in ((int, int)[])[(-14, 24), (0, 24), (14, 24), (-7, 31), (7, 31)])
                    Circle(canvas, x + dx * size, y + dy * size, 2.8f * size, SKColors.Black);
                break;
            case WeatherIcon.Lightning:
                Cloud(canvas, x, y - 4 * size, size, LightGrey);
                Bolt(canvas, x, y, size);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(icon), icon, null);
        }
    }

    /// <summary>Lines stay visible on small icons.</summary>
    private static float LineWidth(float size) => Math.Max(1.5f, 3 * size);

    private static void Sun(SKCanvas canvas, float x, float y, float size)
    {
        for (int i = 0; i < 8; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.PI / 4);
            Line(canvas, x + cos * 17 * size, y + sin * 17 * size, x + cos * 25 * size, y + sin * 25 * size, size, SKStrokeCap.Round);
        }
        Circle(canvas, x, y, 12 * size, SKColors.White);
        using var edge = Stroke(size);
        canvas.DrawCircle(x, y, 12 * size, edge);
    }

    private static void Moon(SKCanvas canvas, float x, float y, float size)
    {
        using var disc = CirclePath(x, y, 19 * size);
        using var shadow = CirclePath(x + 10 * size, y - 7 * size, 16 * size);
        using var crescent = disc.Op(shadow, SKPathOp.Difference);
        using var fill = Fill(SKColors.White);
        using var edge = Stroke(size);
        canvas.DrawPath(crescent, fill);
        canvas.DrawPath(crescent, edge);
    }

    private static SKPath CirclePath(float x, float y, float radius)
    {
        using var builder = new SKPathBuilder();
        builder.AddCircle(x, y, radius);
        return builder.Detach();
    }

    /// <summary>The same shape twice: black and a little larger, then filled.</summary>
    private static void Cloud(SKCanvas canvas, float x, float y, float size, SKColor color)
    {
        foreach (var (dx, dy, r) in Puffs) Circle(canvas, x + dx * size, y + dy * size, (r + 3) * size, SKColors.Black);
        Base(18, SKColors.Black);
        foreach (var (dx, dy, r) in Puffs) Circle(canvas, x + dx * size, y + dy * size, r * size, color);
        Base(15, color);

        void Base(float height, SKColor baseColor)
        {
            using var paint = Fill(baseColor);
            canvas.DrawRect(x - 14 * size, y + 4 * size, 29 * size, height * size, paint);
        }
    }

    private static void Bolt(SKCanvas canvas, float x, float y, float size)
    {
        SKPoint At(float dx, float dy) => new(x + dx * size, y + dy * size);
        using var builder = new SKPathBuilder();
        builder.AddPoly([At(4, 4), At(-9, 20), At(-1, 20), At(-5, 33), At(10, 15), At(2, 15), At(9, 4)], close: true);
        using var path = builder.Detach();
        using var fill = Fill(SKColors.Black);
        canvas.DrawPath(path, fill);
    }

    private static void Line(SKCanvas canvas, float x1, float y1, float x2, float y2, float size, SKStrokeCap cap = SKStrokeCap.Butt)
    {
        using var paint = Stroke(size);
        paint.StrokeCap = cap;
        canvas.DrawLine(x1, y1, x2, y2, paint);
    }

    private static void Circle(SKCanvas canvas, float x, float y, float radius, SKColor color)
    {
        using var paint = Fill(color);
        canvas.DrawCircle(x, y, radius, paint);
    }

    private static SKPaint Fill(SKColor color) => new() { Color = color, IsAntialias = true };

    private static SKPaint Stroke(float size) =>
        new() { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = LineWidth(size) };
}
