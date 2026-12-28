using System.Text.Json.Nodes;
using WallIServer.Storage;

namespace WallIServer.Widgets.Weather;

/// <summary>Keeps the weather of the places on the boards fresh.</summary>
public sealed class WeatherRefresher(WeatherCache cache, DeviceStore devices, WidgetCatalog widgets,
    WidgetSettingsStore settings, TimeProvider time, ILogger<WeatherRefresher> log)
    : WidgetRefresher<Place, WeatherData>(WeatherSettings.Type, cache, devices, widgets, settings, time, log)
{
    protected override IEnumerable<Place> QueriesOf(JsonObject shared, JsonObject own) =>
        WeatherSettings.PlaceOf(shared, own) is { } place ? [place] : [];

    protected override TimeSpan IntervalOf(JsonObject shared) => WeatherSettings.RefreshInterval(shared);
}
