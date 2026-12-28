using System.Collections.Concurrent;
using System.Text.Json;
using WallIServer.Storage;

namespace WallIServer.Widgets.Weather;

/// <summary>
/// The last weather of each place, in memory and in <c>widgets/weather/{lat}_{lon}.json</c> under
/// <c>DataDirectory</c>. One fetch per place runs at a time, shared by all who ask; a failed one is
/// logged and not repeated for 2 minutes.
/// </summary>
public sealed class WeatherCache(IWeatherSource source, DeviceStore devices, TimeProvider time,
    IHostApplicationLifetime lifetime, ILogger<WeatherCache> log)
{
    /// <summary>Weather older than this is not shown.</summary>
    private static readonly TimeSpan ShownFor = TimeSpan.FromHours(6);
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // A file with something missing is damaged.
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly string _root = Path.Combine(devices.DataRoot, "widgets", "weather");
    private readonly ConcurrentDictionary<string, WeatherData> _memory = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new();
    private readonly Dictionary<string, Task> _fetches = []; // also the lock for itself

    /// <summary>The key of a place: places that are sent out as the same coordinates share their weather.</summary>
    internal static string Key(Place place) =>
        $"{OpenMeteoClient.Coordinate(place.Latitude)}_{OpenMeteoClient.Coordinate(place.Longitude)}";

    public static bool CanBeShown(WeatherData data, DateTimeOffset now) => now - data.FetchedAt <= ShownFor;

    /// <summary>The stored weather of any age, or null. Never fetches.</summary>
    public async Task<WeatherData?> ReadAsync(Place place, CancellationToken ct)
    {
        var key = Key(place);
        if (_memory.TryGetValue(key, out var data)) return data;
        var path = FilePath(key);
        if (!File.Exists(path)) return null;
        try
        {
            data = Parse(await File.ReadAllBytesAsync(path, ct));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            log.LogWarning(ex, "Weather of {Place}: the stored file can't be read", key);
            return null;
        }
        return _memory.GetOrAdd(key, data); // a fetch may have been faster
    }

    /// <summary>
    /// The stored weather; with none that can be shown, fetches it and waits that long. What is stored then,
    /// old or null, when that didn't help. Giving up doesn't stop the fetch.
    /// </summary>
    public async Task<WeatherData?> ReadOrFetchAsync(Place place, TimeSpan wait, CancellationToken ct)
    {
        if (await ReadAsync(place, ct) is { } stored && CanBeShown(stored, time.GetUtcNow())) return stored;
        try { await FetchAsync(place, ShownFor).WaitAsync(wait, ct); }
        catch (TimeoutException) { }
        return await ReadAsync(place, ct);
    }

    /// <summary>Fetches when the stored weather is missing or at least that old. A failure keeps what is stored.</summary>
    public async Task RefreshAsync(Place place, TimeSpan maxAge, CancellationToken ct)
    {
        await ReadAsync(place, ct);
        await FetchAsync(place, maxAge).WaitAsync(ct);
    }

    /// <summary>Forgets weather fetched longer ago, and files that can't be read.</summary>
    public void DeleteOlderThan(TimeSpan age)
    {
        var oldest = time.GetUtcNow() - age;
        foreach (var (key, data) in _memory)
            if (data.FetchedAt < oldest) _memory.TryRemove(new(key, data));

        if (!Directory.Exists(_root)) return;
        foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
        {
            try
            {
                try
                {
                    if (Parse(File.ReadAllBytes(path)).FetchedAt >= oldest) continue;
                }
                catch (JsonException) { } // damaged: delete it too
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(ex, "Old weather file {File} can't be deleted", path);
            }
        }
    }

    /// <summary>The running fetch of the place, a new one, or a finished task when none is due.</summary>
    private Task FetchAsync(Place place, TimeSpan maxAge)
    {
        var key = Key(place);
        lock (_fetches)
        {
            if (_fetches.TryGetValue(key, out var running)) return running;
            var now = time.GetUtcNow();
            if (_memory.TryGetValue(key, out var data) && now - data.FetchedAt < maxAge) return Task.CompletedTask;
            if (_failed.TryGetValue(key, out var failedAt) && now - failedAt < Pause) return Task.CompletedTask;
            // On another thread, so that it can't finish before it is listed.
            return _fetches[key] = Task.Run(() => FetchAndStoreAsync(place, key));
        }
    }

    /// <summary>Only app shutdown cancels it: others may be waiting. It never throws.</summary>
    private async Task FetchAndStoreAsync(Place place, string key)
    {
        var stopping = lifetime.ApplicationStopping;
        try
        {
            var data = await source.FetchAsync(place, stopping);
            _memory[key] = data;
            _failed.TryRemove(key, out _);
            await AtomicFile.WriteAllBytesAsync(FilePath(key), JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions), stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _failed[key] = time.GetUtcNow();
            log.LogWarning(ex, "Weather of {Place}: fetching or storing failed", key);
        }
        finally
        {
            lock (_fetches) _fetches.Remove(key);
        }
    }

    private static WeatherData Parse(byte[] json) =>
        JsonSerializer.Deserialize<WeatherData>(json, JsonOptions) ?? throw new JsonException("The file holds null.");

    private string FilePath(string key) => Path.Combine(_root, key + ".json");
}
