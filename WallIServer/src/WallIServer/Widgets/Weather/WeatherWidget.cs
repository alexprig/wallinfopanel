using System.Globalization;
using System.Text.Json.Nodes;

namespace WallIServer.Widgets.Weather;

/// <summary>The weather at one place, fetched from Open-Meteo.</summary>
/// <param name="maxWait">How long the editor waits for weather that has to be fetched first; 5 s by default.</param>
public sealed class WeatherWidget(WeatherCache cache, TimeSpan? maxWait = null) : IWidget
{
    private readonly TimeSpan _maxWait = maxWait ?? TimeSpan.FromSeconds(5);

    public string Type => WeatherSettings.Type;
    public string Name => "Weather";
    public int DefaultWidth => 296;
    public int DefaultHeight => 248;
    public string? Credit => "Weather data by Open-Meteo.com";
    public string? CreditUrl => "https://open-meteo.com/";
    public IReadOnlyList<WidgetSetting> SharedSettings => WeatherSettings.Shared;
    public IReadOnlyList<WidgetSetting> OwnSettings => WeatherSettings.Own;

    public async Task<PreparedWidget> PrepareAsync(WidgetContext context, CancellationToken ct)
    {
        if (WeatherSettings.PlaceOf(context.Shared, context.Own) is not { } place) return Message("Choose a place");
        var data = context.MayWait
            ? await cache.ReadOrFetchAsync(place, _maxWait, ct)
            : await cache.ReadAsync(place, ct);
        if (data is null || !WeatherCache.CanBeShown(data, context.Now)) return Message("No data");

        var interval = WeatherSettings.RefreshInterval(context.Shared);
        // Two missed fetches, but an hour late at most: two long intervals would reach "No data".
        var late = TimeSpan.FromTicks(Math.Min((2 * interval).Ticks, (interval + TimeSpan.FromHours(1)).Ticks));
        bool isLate = context.Now - data.FetchedAt > late;
        // The chart moves on with new weather only, so that the chosen interval decides how often the panel redraws it.
        var view = WeatherView.Create(data, Units(context.Shared), context.Now, hoursFrom: isLate ? context.Now : data.FetchedAt);
        var parts = Parts(context.Own);
        var asOf = isLate
            ? "as of " + WeatherView.LocalTime(data, data.FetchedAt).ToString("HH:mm", CultureInfo.InvariantCulture)
            : null;
        return new((canvas, box) => WeatherDrawing.Draw(canvas, box, view, parts, asOf));
    }

    private static PreparedWidget Message(string message) =>
        new((canvas, box) => WidgetCanvas.Message(canvas, box, message));

    private static WeatherUnits Units(JsonObject shared) => new(
        shared["temperature"]!.GetValue<string>(), shared["wind"]!.GetValue<string>(), shared["pressure"]!.GetValue<string>());

    /// <summary>The chosen parts, in the order they are shown, however they were saved.</summary>
    private static IReadOnlyList<WeatherPart> Parts(JsonObject own)
    {
        var chosen = own["parts"]!.AsArray().Select(p => p!.GetValue<string>()).ToHashSet();
        return [.. Enum.GetValues<WeatherPart>().Where(p => chosen.Contains(p.ToString().ToLowerInvariant()))];
    }
}
