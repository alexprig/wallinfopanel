using WallIServer.Boards;
using WallIServer.Storage;

namespace WallIServer.Widgets.Weather;

/// <summary>
/// Keeps the weather of the places on the boards fresh, so that drawing a panel never waits for the
/// internet. Runs at start and then every minute.
/// </summary>
public sealed class WeatherRefresher(WeatherCache cache, DeviceStore devices, WidgetCatalog widgets,
    WidgetSettingsStore settings, TimeProvider time, ILogger<WeatherRefresher> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Refreshing the weather failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (widgets.Find(WeatherSettings.Type) is not { } widget) return;
        var shared = await settings.LoadAsync(widget, ct);
        var interval = WeatherSettings.RefreshInterval(shared);
        var places = new Dictionary<string, Place>();
        foreach (var device in await devices.ListAsync(ct))
        {
            try // one odd board must not stop the others
            {
                Board board;
                using (await devices.AcquireAsync(device.Id, ct))
                    board = await devices.LoadBoardAsync(device.Id, ct);
                foreach (var c in board.Components.OfType<WidgetComponent>().Where(c => c.Widget == WeatherSettings.Type))
                    if (WeatherSettings.PlaceOf(shared, WidgetCatalog.WithDefaults(widget.OwnSettings, c.Settings)) is { } place)
                        places.TryAdd(WeatherCache.Key(place), place);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogError(ex, "Weather: the board of device {Device} can't be read", device.Id);
            }
        }

        await Task.WhenAll(places.Values.Select(p => cache.RefreshAsync(p, interval, ct)));
        cache.DeleteOlderThan(KeepFor);
    }
}
