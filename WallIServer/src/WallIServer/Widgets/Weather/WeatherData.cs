namespace WallIServer.Widgets.Weather;

/// <summary>The weather of one place. Always °C, m/s and hPa; units are converted when drawing.</summary>
/// <param name="TimeZone">IANA time zone of the place.</param>
public sealed record WeatherData(DateTimeOffset FetchedAt, string TimeZone, CurrentWeather Current,
    IReadOnlyList<HourWeather> Hours, IReadOnlyList<DayWeather> Days) : IFetchedData;

/// <summary>The weather now. <c>Code</c> is the WMO weather code.</summary>
public sealed record CurrentWeather(double Temperature, double FeelsLike, int Humidity, int Code, bool IsDay,
    double PressureHpa, double WindMs, int WindDegrees);

public sealed record HourWeather(DateTimeOffset Time, double Temperature, int? RainChance);

/// <summary>One day; <c>Start</c> is its midnight at the place.</summary>
public sealed record DayWeather(DateTimeOffset Start, int Code, double High, double Low, double? Uv);

/// <summary>A place found by name.</summary>
public sealed record PlaceResult(string Name, string Region, double Latitude, double Longitude);

/// <summary>Where the weather comes from.</summary>
public interface IWeatherSource
{
    /// <exception cref="WeatherException">The fetch failed, for whatever reason.</exception>
    Task<WeatherData> FetchAsync(Place place, CancellationToken ct);

    /// <exception cref="WeatherException">The search failed, for whatever reason.</exception>
    Task<IReadOnlyList<PlaceResult>> SearchAsync(string query, CancellationToken ct);
}

/// <summary>The weather service can't be reached or its answer can't be used.</summary>
public sealed class WeatherException(string message, Exception? inner = null) : Exception(message, inner);
