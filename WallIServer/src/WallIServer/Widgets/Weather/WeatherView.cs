using System.Globalization;

namespace WallIServer.Widgets.Weather;

/// <summary>The chosen units, by their values in <see cref="WeatherSettings"/>.</summary>
public sealed record WeatherUnits(string Temperature, string Wind, string Pressure);

/// <summary>One hour of the chart. <c>Celsius</c> places the point, <c>Temperature</c> is its label.</summary>
public sealed record ForecastHour(string Label, double Celsius, string Temperature, int? RainChance);

public sealed record ForecastDay(string Name, WeatherIcon Icon, string High, string Low);

/// <summary>All texts and numbers to draw, chosen for one moment.</summary>
public sealed record WeatherView(WeatherIcon Icon, string Temperature, string Description, string FeelsLike, string High, string Low,
    string Wind, string Humidity, string PressureUnit, string Pressure, string Uv,
    IReadOnlyList<ForecastHour> Hours, IReadOnlyList<ForecastDay> Days)
{
    public const int HourCount = 12;
    public const int DayCount = 4;
    private const string Missing = "–";

    private static readonly string[] Directions = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    /// <summary>Hours and days follow the time zone of the place; those before <paramref name="now"/> are left out.</summary>
    /// <param name="hoursFrom">When the hours start, if not now.</param>
    public static WeatherView Create(WeatherData data, WeatherUnits units, DateTimeOffset now, DateTimeOffset? hoursFrom = null)
    {
        var firstHour = hoursFrom ?? now;
        var current = data.Current;
        var (description, icon) = WeatherCodes.Describe(current.Code, current.IsDay);
        var (pressureUnit, pressure) = PressureIn(current.PressureHpa, units.Pressure);
        var date = LocalTime(data, now).Date;
        var today = data.Days.FirstOrDefault(d => d.Start.Date == date);
        string Degrees(double celsius) => Whole(units.Temperature == "f" ? celsius * 9 / 5 + 32 : celsius) + "°";

        return new WeatherView(icon, Degrees(current.Temperature), description, Degrees(current.FeelsLike),
            today is null ? Missing : Degrees(today.High), today is null ? Missing : Degrees(today.Low),
            $"{Whole(WindSpeed(current.WindMs, units.Wind))} {Direction(current.WindDegrees)}",
            Whole(current.Humidity) + "%", pressureUnit, pressure, today?.Uv is { } uv ? Whole(uv) : Missing,
            [.. data.Hours.Where(h => h.Time.AddHours(1) > firstHour).Take(HourCount).Select(h => new ForecastHour(
                LocalTime(data, h.Time).ToString("HH", CultureInfo.InvariantCulture), h.Temperature, Degrees(h.Temperature), h.RainChance))],
            [.. data.Days.Where(d => d.Start.Date > date).Take(DayCount).Select(d => new ForecastDay(
                d.Start.ToString("ddd", CultureInfo.InvariantCulture).ToUpperInvariant(),
                WeatherCodes.Describe(d.Code, isDay: true).Icon, Degrees(d.High), Degrees(d.Low)))]);
    }

    /// <summary>The time at the place. If the server doesn't know the time zone, the offset of the days is used.</summary>
    public static DateTimeOffset LocalTime(WeatherData data, DateTimeOffset time) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(data.TimeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(time, zone)
            : time.ToOffset(data.Days.Count > 0 ? data.Days[0].Start.Offset : TimeSpan.Zero);

    private static double WindSpeed(double metersPerSecond, string unit) => metersPerSecond * unit switch
    {
        "kmh" => 3.6,
        "ms" => 1,
        "mph" => 2.23694,
        "kn" => 1.94384,
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null),
    };

    private static (string Unit, string Value) PressureIn(double hpa, string unit) => unit switch
    {
        "hpa" => ("hPa", Whole(hpa)),
        "mmhg" => ("mmHg", Whole(hpa * 0.750062)),
        "inhg" => ("inHg", (hpa * 0.02953).ToString("0.00", CultureInfo.InvariantCulture)),
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null),
    };

    private static string Direction(int degrees) => Directions[(int)Math.Round(degrees / 45.0, MidpointRounding.AwayFromZero) & 7];

    /// <summary>Rounded half away from zero; a whole number has no "-0".</summary>
    private static string Whole(double value) =>
        ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
}
