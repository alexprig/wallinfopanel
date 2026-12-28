using System.Text.Json.Nodes;
using WallIServer.Boards;
using WallIServer.Storage;

namespace WallIServer.Widgets;

/// <summary>
/// Keeps the data of one kind of widget on the boards fresh, so that drawing a panel never waits for the
/// internet. Runs at start and then every minute.
/// </summary>
public abstract class WidgetRefresher<TQuery, TData>(string type, WidgetDataCache<TQuery, TData> cache, DeviceStore devices,
    WidgetCatalog widgets, WidgetSettingsStore settings, TimeProvider time, ILogger log) : BackgroundService
    where TQuery : class where TData : class, IFetchedData
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(24);

    /// <summary>What a copy with these settings needs.</summary>
    protected abstract IEnumerable<TQuery> QueriesOf(JsonObject shared, JsonObject own);

    protected abstract TimeSpan IntervalOf(JsonObject shared);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Refreshing the data of {Widget} failed", type);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (widgets.Find(type) is not { } widget) return;
        var shared = await settings.LoadAsync(widget, ct);
        var interval = IntervalOf(shared);
        var queries = new Dictionary<string, TQuery>();
        foreach (var device in await devices.ListAsync(ct))
        {
            try // one odd board must not stop the others
            {
                Board board;
                using (await devices.AcquireAsync(device.Id, ct))
                    board = await devices.LoadBoardAsync(device.Id, ct);
                foreach (var c in board.Components.OfType<WidgetComponent>().Where(c => c.Widget == type))
                    foreach (var query in QueriesOf(shared, WidgetCatalog.WithDefaults(widget.OwnSettings, c.Settings)))
                        queries.TryAdd(cache.KeyOf(query), query);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogError(ex, "{Widget}: the board of device {Device} can't be read", type, device.Id);
            }
        }

        await Task.WhenAll(queries.Values.Select(q => cache.RefreshAsync(q, interval, ct)));
        cache.DeleteOlderThan(KeepFor);
    }
}
