using WallIServer.Storage;

namespace WallIServer.Widgets.Weather;

/// <summary>The last weather of each place.</summary>
public sealed class WeatherCache(IWeatherSource source, DeviceStore devices, TimeProvider time,
    IHostApplicationLifetime lifetime, ILogger<WeatherCache> log)
    : WidgetDataCache<Place, WeatherData>(WeatherSettings.Type, ShownFor, devices, time, lifetime, log)
{
    private static readonly TimeSpan ShownFor = TimeSpan.FromHours(6);

    public static bool CanBeShown(WeatherData data, DateTimeOffset now) => now - data.FetchedAt <= ShownFor;

    /// <summary>The coordinates that are sent out: places with the same ones share their weather.</summary>
    public override string KeyOf(Place place) =>
        $"{OpenMeteoClient.Coordinate(place.Latitude)}_{OpenMeteoClient.Coordinate(place.Longitude)}";

    protected override Task<WeatherData> FetchDataAsync(Place place, CancellationToken ct) => source.FetchAsync(place, ct);
}
