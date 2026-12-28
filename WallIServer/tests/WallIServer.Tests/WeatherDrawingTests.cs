using System.Globalization;
using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Widgets;
using WallIServer.Widgets.Weather;

namespace WallIServer.Tests;

/// <summary>Weather made up for the tests.</summary>
internal static class SampleWeather
{
    public static readonly WeatherUnits Metric = new("c", "kmh", "hpa");
    /// <summary>07:42 on a Monday in Berlin, as in the sample dashboard.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 23, 7, 42, 0, TimeSpan.FromHours(1));

    /// <summary>24 hours from the current one and 6 days from today, all in the time zone of the place.</summary>
    public static WeatherData Data(DateTimeOffset? now = null, string timeZone = "Europe/Berlin", int code = 2, bool isDay = true)
    {
        var local = TimeZoneInfo.ConvertTime(now ?? Now, TimeZoneInfo.FindSystemTimeZoneById(timeZone));
        var midnight = new DateTimeOffset(local.Date, local.Offset);
        double[] temperatures = [3, 4, 5, 6, 7, 8, 9, 8, 7, 6, 5, 4];
        int[] rain = [10, 10, 20, 45, 65, 70, 55, 35, 20, 10, 10, 5];
        (int Code, double High, double Low)[] days = [(2, 9, 2), (2, 8, 1), (63, 5, 2), (3, 4, -1), (0, 7, 0), (71, 1, -3)];
        return new WeatherData(local, timeZone, new CurrentWeather(6, 3, 78, code, isDay, 1016, 14 / 3.6, 225),
            [.. Enumerable.Range(0, 24).Select(i => new HourWeather(midnight.AddHours(local.Hour + i), temperatures[i % 12], rain[i % 12]))],
            [.. days.Select((d, i) => new DayWeather(midnight.AddDays(i), d.Code, d.High, d.Low, i + 1.2))]);
    }

    public static WeatherView View(WeatherData? data = null) => WeatherView.Create(data ?? Data(), Metric, Now);
}

public class WeatherViewTests
{
    [Fact]
    public void ShowsTheValues()
    {
        var view = SampleWeather.View();
        Assert.Equal(("6°", "Partly cloudy", "3°", "9°", "2°"),
            (view.Temperature, view.Description, view.FeelsLike, view.High, view.Low));
        Assert.Equal(("14 SW", "78%", "hPa", "1016", "1"),
            (view.Wind, view.Humidity, view.PressureUnit, view.Pressure, view.Uv));
        Assert.Equal(["TUE", "WED", "THU", "FRI"], view.Days.Select(d => d.Name));
        Assert.Equal(new ForecastDay("THU", WeatherIcon.Cloudy, "4°", "-1°"), view.Days[2]);
        Assert.Equal(new ForecastHour("07", 3, "3°", 10), view.Hours[0]);
    }

    [Fact]
    public void Hours_StartAtTheCurrentHour_InThePlacesTimeZone()
    {
        var fetched = new DateTimeOffset(2026, 12, 28, 10, 20, 0, TimeSpan.Zero); // 19:20 in Tokyo
        var view = WeatherView.Create(SampleWeather.Data(fetched, "Asia/Tokyo"), SampleWeather.Metric, fetched.AddHours(2));
        Assert.Equal(["21", "22", "23", "00", "01", "02", "03", "04", "05", "06", "07", "08"], view.Hours.Select(h => h.Label));
    }

    [Fact]
    public void AfterMidnight_TodayMovesOn()
    {
        var fetched = new DateTimeOffset(2026, 11, 23, 23, 30, 0, TimeSpan.FromHours(1)); // a Monday
        var view = WeatherView.Create(SampleWeather.Data(fetched), SampleWeather.Metric, fetched.AddHours(1));
        Assert.Equal(("8°", "1°", "2"), (view.High, view.Low, view.Uv));
        Assert.Equal(["WED", "THU", "FRI", "SAT"], view.Days.Select(d => d.Name));
    }

    [Fact]
    public void Units_AreConverted()
    {
        var data = SampleWeather.Data();
        data = data with { Current = data.Current with { Temperature = 14, WindMs = 10, WindDegrees = 0, PressureHpa = 1016 } };
        WeatherView With(string temperature, string wind, string pressure) =>
            WeatherView.Create(data, new WeatherUnits(temperature, wind, pressure), SampleWeather.Now);

        var view = With("f", "kmh", "mmhg");
        Assert.Equal(("57°", "36 N", "mmHg", "762"), (view.Temperature, view.Wind, view.PressureUnit, view.Pressure));
        view = With("c", "mph", "inhg");
        Assert.Equal(("14°", "22 N", "inHg", "30.00"), (view.Temperature, view.Wind, view.PressureUnit, view.Pressure));
        Assert.Equal("10 N", With("c", "ms", "hpa").Wind);
        Assert.Equal("19 N", With("c", "kn", "hpa").Wind);
    }

    [Theory]
    [InlineData(-0.4, "0°")]
    [InlineData(-0.5, "-1°")]
    [InlineData(2.5, "3°")]
    public void MinusZero_IsZero(double temperature, string expected)
    {
        var data = SampleWeather.Data();
        Assert.Equal(expected, SampleWeather.View(data with { Current = data.Current with { Temperature = temperature } }).Temperature);
    }

    [Fact]
    public void MissingUv_IsDash()
    {
        var data = SampleWeather.Data();
        Assert.Equal("–", SampleWeather.View(data with { Days = [.. data.Days.Select(d => d with { Uv = null })] }).Uv);
    }

    [Theory]
    [InlineData(22, "N")]
    [InlineData(23, "NE")]
    [InlineData(180, "S")]
    [InlineData(337, "NW")]
    [InlineData(338, "N")]
    [InlineData(360, "N")]
    public void WindDirection_HasEightPoints(int degrees, string expected)
    {
        var data = SampleWeather.Data();
        Assert.Equal("14 " + expected, SampleWeather.View(data with { Current = data.Current with { WindDegrees = degrees } }).Wind);
    }

    [Fact]
    public void Texts_DontFollowTheServersLanguage()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var view = WeatherView.Create(SampleWeather.Data(), new WeatherUnits("c", "kmh", "inhg"), SampleWeather.Now);
            Assert.Equal("30.00", view.Pressure);
            Assert.Equal("TUE", view.Days[0].Name);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void NoHoursOrDays_IsAnEmptyView()
    {
        var view = SampleWeather.View(SampleWeather.Data() with { Hours = [], Days = [] });
        Assert.Empty(view.Hours);
        Assert.Empty(view.Days);
        Assert.Equal(("–", "–", "–"), (view.High, view.Low, view.Uv));
    }

    [Theory]
    [InlineData(new[] { 0 }, "Clear", WeatherIcon.Sun)]
    [InlineData(new[] { 1 }, "Mostly clear", WeatherIcon.Sun)]
    [InlineData(new[] { 2 }, "Partly cloudy", WeatherIcon.SunAndCloud)]
    [InlineData(new[] { 3 }, "Cloudy", WeatherIcon.Cloudy)]
    [InlineData(new[] { 45, 48 }, "Fog", WeatherIcon.Fog)]
    [InlineData(new[] { 51, 53, 55 }, "Drizzle", WeatherIcon.Rain)]
    [InlineData(new[] { 56, 57 }, "Freezing drizzle", WeatherIcon.Rain)]
    [InlineData(new[] { 61 }, "Light rain", WeatherIcon.Rain)]
    [InlineData(new[] { 63 }, "Rain", WeatherIcon.Rain)]
    [InlineData(new[] { 65 }, "Heavy rain", WeatherIcon.Rain)]
    [InlineData(new[] { 66, 67 }, "Freezing rain", WeatherIcon.Rain)]
    [InlineData(new[] { 71 }, "Light snow", WeatherIcon.Snow)]
    [InlineData(new[] { 73 }, "Snow", WeatherIcon.Snow)]
    [InlineData(new[] { 75 }, "Heavy snow", WeatherIcon.Snow)]
    [InlineData(new[] { 77 }, "Snow grains", WeatherIcon.Snow)]
    [InlineData(new[] { 80, 81 }, "Showers", WeatherIcon.Rain)]
    [InlineData(new[] { 82 }, "Heavy showers", WeatherIcon.Rain)]
    [InlineData(new[] { 85, 86 }, "Snow showers", WeatherIcon.Snow)]
    [InlineData(new[] { 95 }, "Thunderstorm", WeatherIcon.Lightning)]
    [InlineData(new[] { 96, 99 }, "Thunderstorm, hail", WeatherIcon.Lightning)]
    [InlineData(new[] { 4, -1, 100 }, "Unknown", WeatherIcon.Cloudy)]
    public void Codes_HaveTextAndIcon(int[] codes, string text, WeatherIcon icon) =>
        Assert.All(codes, code => Assert.Equal((text, icon), WeatherCodes.Describe(code, isDay: true)));

    [Theory]
    [InlineData(0, WeatherIcon.Moon)]
    [InlineData(1, WeatherIcon.Moon)]
    [InlineData(2, WeatherIcon.MoonAndCloud)]
    [InlineData(3, WeatherIcon.Cloudy)]
    public void AtNight_TheMoonShows(int code, WeatherIcon icon) =>
        Assert.Equal(icon, SampleWeather.View(SampleWeather.Data(code: code, isDay: false)).Icon);

    [Fact]
    public void ForecastDays_UseTheDayIcons_AtNight() =>
        Assert.Equal([WeatherIcon.SunAndCloud, WeatherIcon.Rain, WeatherIcon.Cloudy, WeatherIcon.Sun],
            SampleWeather.View(SampleWeather.Data(isDay: false)).Days.Select(d => d.Icon));
}

public class WeatherDrawingTests
{
    private static readonly WeatherPart[] All = [WeatherPart.Now, WeatherPart.Details, WeatherPart.Hours, WeatherPart.Forecast];

    /// <summary>The weather on a white 296 × 248 box at the top left, as the panel shows it.</summary>
    private static byte[] Render(WeatherView view, params WeatherPart[] parts)
    {
        var board = new Board { Components = [new WidgetComponent { Widget = "weather", W = 296, H = 248, Background = Gray2.White }] };
        WidgetDrawing drawing = (canvas, box) => WeatherDrawing.Draw(canvas, box, view, parts, asOf: null);
        return BoardRenderer.Render(board, new Dictionary<string, Parameter>(), new Dictionary<string, byte[]>(),
            new Dictionary<int, WidgetDrawing> { [0] = drawing });
    }

    private static WeatherView WithHours(Func<HourWeather, HourWeather> change)
    {
        var data = SampleWeather.Data();
        return SampleWeather.View(data with { Hours = [.. data.Hours.Select(change)] });
    }

    /// <summary>Draws without a clip and fails on any pixel outside the box; returns how many are drawn inside.</summary>
    private static int DrawnInside(int w, int h, Action<SKCanvas, SKRect> draw)
    {
        const int Margin = 40;
        using var bitmap = new SKBitmap(new SKImageInfo(w + 2 * Margin, h + 2 * Margin, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        draw(canvas, SKRect.Create(Margin, Margin, w, h));
        int inside = 0;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                if (bitmap.GetPixel(x, y).Alpha < ImageComposer.OpaqueAlpha) continue;
                inside++;
                Assert.True(x >= Margin && x < Margin + w && y >= Margin && y < Margin + h, $"{x - Margin}, {y - Margin} is outside");
            }
        }
        return inside;
    }

    [Theory]
    [InlineData(296, 248)]
    [InlineData(592, 248)]
    [InlineData(792, 80)]
    [InlineData(296, 100)]
    [InlineData(144, 64)]
    public void StaysInsideItsBox(int w, int h)
    {
        // Wide values: three digits, long names, full rain bars.
        var data = SampleWeather.Data(code: 96);
        data = data with
        {
            Current = data.Current with { Temperature = 40, FeelsLike = 45, Humidity = 100, WindMs = 60 },
            Hours = [.. data.Hours.Select(t => t with { Temperature = t.Temperature + 38, RainChance = 100 })],
            Days = [.. data.Days.Select(d => d with { High = 41, Low = 39, Uv = 11 })],
        };
        var view = WeatherView.Create(data, new WeatherUnits("f", "kmh", "inhg"), SampleWeather.Now);
        Assert.True(DrawnInside(w, h, (canvas, box) => WeatherDrawing.Draw(canvas, box, view, All, "as of 14:30")) > 0);
        foreach (var part in All)
            Assert.True(DrawnInside(w, h, (canvas, box) => WeatherDrawing.Draw(canvas, box, view, [part], null)) > 0);
        Assert.True(DrawnInside(w, h, (canvas, box) => WeatherDrawing.DrawMessage(canvas, box, "Choose a place")) > 0);
    }

    [Fact]
    public void UsesAll4Greys() =>
        Assert.Equal([0, 1, 2, 3], Gray2.Unpack(Render(SampleWeather.View(), All)).Distinct().Order().Select(l => (int)l));

    [Fact]
    public void SameInput_SameBytes() =>
        Assert.Equal(Render(SampleWeather.View(), All), Render(SampleWeather.View(), All));

    [Fact]
    public void EqualTemperatures_DontFail()
    {
        // Within the smallest span of 4 °C, the same line for any temperature: only the labels differ.
        var flat = WithHours(h => h with { Temperature = 5 });
        Assert.Equal(Render(flat, WeatherPart.Hours),
            Render(flat with { Hours = [.. flat.Hours.Select(h => h with { Celsius = 20 })] }, WeatherPart.Hours));
        Assert.NotEqual(Gray2.CreateWhiteBody(), Render(flat, WeatherPart.Hours));
    }

    [Fact]
    public void NullRain_DrawsNoBar()
    {
        var noBars = Render(WithHours(h => h with { RainChance = 0 }), WeatherPart.Hours);
        Assert.Equal(noBars, Render(WithHours(h => h with { RainChance = null }), WeatherPart.Hours));
        Assert.NotEqual(noBars, Render(WithHours(h => h with { RainChance = 50 }), WeatherPart.Hours));
    }

    [Fact]
    public void MissingHoursAndDays_DontFail()
    {
        var full = SampleWeather.View();
        for (int count = 0; count < 4; count++)
            Render(full with { Hours = [.. full.Hours.Take(count)], Days = [.. full.Days.Take(count)] }, All);
    }

    [Fact]
    public void NoParts_DrawNothing() => Assert.Equal(Gray2.CreateWhiteBody(), Render(SampleWeather.View()));

    [Theory]
    [InlineData(8, 8)]
    [InlineData(2000, 2000)]
    public void ExtremeBoxes_DontFail(int w, int h)
    {
        using var bitmap = new SKBitmap(100, 100);
        using var canvas = new SKCanvas(bitmap);
        var box = SKRect.Create(-50, -50, w, h);
        foreach (var asOf in new[] { null, "as of 14:30" })
            WeatherDrawing.Draw(canvas, box, SampleWeather.View(), All, asOf);
        WeatherDrawing.DrawMessage(canvas, box, "No data");
    }

    [Fact]
    public void AsOf_IsDrawnBelowTheParts()
    {
        var board = SKRect.Create(0, 0, 296, 248);
        using var bitmap = new SKBitmap(296, 248);
        using var canvas = new SKCanvas(bitmap);
        int InkInStrip(string? asOf)
        {
            canvas.Clear(SKColors.White);
            WeatherDrawing.Draw(canvas, board, SampleWeather.View(), [WeatherPart.Now], asOf);
            return Enumerable.Range(0, 296 * 12).Count(i => bitmap.GetPixel(i % 296, 236 + i / 296).Red < 128);
        }
        Assert.Equal(0, InkInStrip(null));
        Assert.True(InkInStrip("as of 14:30") > 20);
    }
}
