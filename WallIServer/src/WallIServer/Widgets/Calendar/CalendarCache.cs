using System.Security.Cryptography;
using System.Text;
using WallIServer.Storage;

namespace WallIServer.Widgets.Calendar;

/// <summary>The last events of each calendar link.</summary>
public sealed class CalendarCache(ICalendarSource source, DeviceStore devices, TimeProvider time,
    IHostApplicationLifetime lifetime, ILogger<CalendarCache> log)
    : WidgetDataCache<string, CalendarData>(CalendarSettings.Type, ShownFor, devices, time, lifetime, log)
{
    private static readonly TimeSpan ShownFor = TimeSpan.FromHours(24);

    public static bool CanBeShown(CalendarData data, DateTimeOffset now) => now - data.FetchedAt <= ShownFor;

    /// <summary>A hash: who knows the link can read the calendar, and the key gets into the log.</summary>
    public override string KeyOf(string link) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CalendarClient.Address(link))))[..16];

    protected override Task<CalendarData> FetchDataAsync(string link, CancellationToken ct) => source.FetchAsync(link, ct);
}
