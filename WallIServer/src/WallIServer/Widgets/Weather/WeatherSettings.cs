using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WallIServer.Widgets.Weather;

/// <summary>The settings of the weather widget.</summary>
public static class WeatherSettings
{
    public const string Type = "weather";

    public static IReadOnlyList<WidgetSetting> Shared { get; } =
    [
        new("place", "Default place", SettingKind.Place, null),
        new("temperature", "Temperature", SettingKind.Choice, "c", [new("c", "°C"), new("f", "°F")]),
        new("wind", "Wind", SettingKind.Choice, "kmh",
            [new("kmh", "km/h"), new("ms", "m/s"), new("mph", "mph"), new("kn", "kn")]),
        new("pressure", "Pressure", SettingKind.Choice, "hpa", [new("hpa", "hPa"), new("mmhg", "mmHg"), new("inhg", "inHg")]),
        new("refreshMinutes", "Update every", SettingKind.Choice, "30",
            [new("15", "15 minutes"), new("30", "30 minutes"), new("60", "1 hour"), new("120", "2 hours"), new("180", "3 hours"), new("240", "4 hours")],
            "The widget changes only then. With grey, each change makes the panel flash."),
    ];

    public static IReadOnlyList<WidgetSetting> Own { get; } =
    [
        new("place", "Place", SettingKind.Place, null),
        new("parts", "Parts", SettingKind.Flags, new JsonArray("now", "details", "hours", "forecast"),
            [new("now", "Now"), new("details", "Details"), new("hours", "Next 12 hours"), new("forecast", "Forecast")],
            "Parts that don't fit are left out, the last one first."),
    ];

    /// <summary>The place of one copy: its own, else the shared default, else null.</summary>
    public static Place? PlaceOf(JsonObject shared, JsonObject own) =>
        (own["place"] ?? shared["place"])?.Deserialize<Place>(JsonSerializerOptions.Web);

    public static TimeSpan RefreshInterval(JsonObject shared) =>
        TimeSpan.FromMinutes(int.Parse(shared["refreshMinutes"]!.GetValue<string>(), CultureInfo.InvariantCulture));
}
