using System.Text.Json.Nodes;
using WallIServer.Storage;

namespace WallIServer.Widgets.Calendar;

/// <summary>Keeps the calendars on the boards fresh.</summary>
public sealed class CalendarRefresher(CalendarCache cache, DeviceStore devices, WidgetCatalog widgets,
    WidgetSettingsStore settings, TimeProvider time, ILogger<CalendarRefresher> log)
    : WidgetRefresher<string, CalendarData>(CalendarSettings.Type, cache, devices, widgets, settings, time, log)
{
    protected override IEnumerable<string> QueriesOf(JsonObject shared, JsonObject own) => CalendarSettings.LinksOf(own);

    protected override TimeSpan IntervalOf(JsonObject shared) => TimeSpan.FromMinutes(15);
}
