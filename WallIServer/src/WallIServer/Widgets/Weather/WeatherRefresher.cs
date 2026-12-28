using System.Text.Json.Nodes;
using WallIServer.Storage;

namespace WallIServer.Widgets.Weather;

/// <summary>Keeps the weather of the places on the boards fresh.</summary>
public sealed class WeatherRefresher(WeatherCache cache, DeviceStore devices, WidgetCatalog widgets,
    WidgetSettingsStore settings, TimeProvider time, ILogger<WeatherRefresher> log)
    : WidgetRefresher<Place, WeatherData>(WeatherSettings.Type, cache, devices, widgets, settings, time, log)
{
    protected override Place? QueryOf(JsonObject shared, JsonObject own) => WeatherSettings.PlaceOf(shared, own);

    protected override TimeSpan IntervalOf(JsonObject shared) => WeatherSettings.RefreshInterval(shared);
}
