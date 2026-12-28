using System.Globalization;
using System.Text.Json;

namespace WallIServer.Widgets.Weather;

/// <summary>Weather and place search from Open-Meteo.com.</summary>
public sealed class OpenMeteoClient(IHttpClientFactory http, TimeProvider time) : IWeatherSource
{
    public const string HttpClientName = "open-meteo";

    private const string ForecastUrl = "https://api.open-meteo.com/v1/forecast";
    private const string SearchUrl = "https://geocoding-api.open-meteo.com/v1/search";

    // 24 hours and 6 days leave enough to draw from an answer that is 6 h old.
    private const string ForecastQuery =
        "timezone=auto&timeformat=unixtime&wind_speed_unit=ms&forecast_hours=24&forecast_days=6"
        + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day,pressure_msl,wind_speed_10m,wind_direction_10m"
        + "&hourly=temperature_2m,precipitation_probability"
        + "&daily=weather_code,temperature_2m_max,temperature_2m_min,uv_index_max";

    /// <summary>A coordinate with the 2 decimals (about 1 km) that are sent out.</summary>
    internal static string Coordinate(double degrees) => degrees.ToString("F2", CultureInfo.InvariantCulture);

    public Task<WeatherData> FetchAsync(Place place, CancellationToken ct) =>
        GetAsync($"{ForecastUrl}?latitude={Coordinate(place.Latitude)}&longitude={Coordinate(place.Longitude)}&{ForecastQuery}",
            ReadForecast, ct);

    public Task<IReadOnlyList<PlaceResult>> SearchAsync(string query, CancellationToken ct) =>
        GetAsync($"{SearchUrl}?name={Uri.EscapeDataString(query)}&count=8&language=en&format=json", ReadPlaces, ct);

    private async Task<T> GetAsync<T>(string url, Func<JsonElement, T> read, CancellationToken ct)
    {
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var json = JsonDocument.Parse(await client.GetByteArrayAsync(url, ct));
            return read(json.RootElement);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) // HTTP errors, the timeout and unusable JSON
        {
            throw new WeatherException($"Open-Meteo gave no usable answer: {ex.Message}", ex);
        }
    }

    private WeatherData ReadForecast(JsonElement root)
    {
        var now = root.GetProperty("current");
        var current = new CurrentWeather(Number(now, "temperature_2m"), Number(now, "apparent_temperature"),
            Whole(now, "relative_humidity_2m"), Whole(now, "weather_code"), Whole(now, "is_day") == 1,
            Number(now, "pressure_msl"), Number(now, "wind_speed_10m"), Whole(now, "wind_direction_10m"));

        var h = root.GetProperty("hourly");
        var hours = Enumerable.Range(0, h.GetProperty("time").GetArrayLength()).Select(i => new HourWeather(
            Time(h.GetProperty("time")[i]),
            h.GetProperty("temperature_2m")[i].GetDouble(),
            h.GetProperty("precipitation_probability")[i] is { ValueKind: not JsonValueKind.Null } rain ? rain.GetInt32() : null));

        var zone = root.GetProperty("timezone").GetString()!;
        var offset = TimeSpan.FromSeconds(Whole(root, "utc_offset_seconds"));
        var d = root.GetProperty("daily");
        var days = Enumerable.Range(0, d.GetProperty("time").GetArrayLength()).Select(i => new DayWeather(
            Midnight(Time(d.GetProperty("time")[i]), offset, zone),
            d.GetProperty("weather_code")[i].GetInt32(),
            d.GetProperty("temperature_2m_max")[i].GetDouble(),
            d.GetProperty("temperature_2m_min")[i].GetDouble(),
            d.GetProperty("uv_index_max")[i] is { ValueKind: not JsonValueKind.Null } uv ? uv.GetDouble() : null));

        return new WeatherData(time.GetUtcNow(), zone, current, [.. hours], [.. days]);
    }

    private static IReadOnlyList<PlaceResult> ReadPlaces(JsonElement root)
    {
        if (!root.TryGetProperty("results", out var results)) return []; // no matches
        return [.. results.EnumerateArray().Select(r => new PlaceResult(
            r.GetProperty("name").GetString()!,
            string.Join(", ", new[] { Text(r, "admin1"), Text(r, "country") }.Where(s => !string.IsNullOrEmpty(s))),
            Number(r, "latitude"), Number(r, "longitude")))];
    }

    /// <summary>
    /// The midnight that starts a day. Open-Meteo may count every day with today's offset, which is an hour
    /// off after a summer time change, so only the date is taken from it.
    /// </summary>
    private static DateTimeOffset Midnight(DateTimeOffset start, TimeSpan offset, string zone)
    {
        var date = (start.ToOffset(offset).DateTime + TimeSpan.FromHours(12)).Date; // the nearest midnight
        return TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var z)
            ? new DateTimeOffset(date, z.GetUtcOffset(date))
            : new DateTimeOffset(date, offset);
    }

    private static DateTimeOffset Time(JsonElement seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds.GetInt64());
    private static double Number(JsonElement json, string name) => json.GetProperty(name).GetDouble();
    private static int Whole(JsonElement json, string name) => json.GetProperty(name).GetInt32();
    private static string? Text(JsonElement json, string name) => json.TryGetProperty(name, out var v) ? v.GetString() : null;
}
