using System.Collections.Concurrent;
using System.Text.Json;
using WallIServer.Storage;

namespace WallIServer.Widgets;

/// <summary>Data that knows when it was fetched.</summary>
public interface IFetchedData
{
    DateTimeOffset FetchedAt { get; }
}

/// <summary>
/// The last data of each query, in memory and in <c>widgets/{type}/{key}.json</c> under
/// <c>DataDirectory</c>. One fetch per key runs at a time, shared by all who ask; a failed one is
/// logged and not repeated for 2 minutes.
/// </summary>
/// <param name="shownFor">Data older than this is not shown.</param>
public abstract class WidgetDataCache<TQuery, TData>(string type, TimeSpan shownFor, DeviceStore devices, TimeProvider time,
    IHostApplicationLifetime lifetime, ILogger log) where TData : class, IFetchedData
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // A file with something missing is damaged.
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly string _root = Path.Combine(devices.DataRoot, "widgets", type);
    private readonly ConcurrentDictionary<string, TData> _memory = new();
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Exception Reason)> _failed = new();
    private readonly Dictionary<string, Task> _fetches = []; // also the lock for itself

    /// <summary>The name of the query's file, also used in the log.</summary>
    public abstract string KeyOf(TQuery query);

    protected abstract Task<TData> FetchDataAsync(TQuery query, CancellationToken ct);

    /// <summary>The stored data of any age, or null. Never fetches.</summary>
    public async Task<TData?> ReadAsync(TQuery query, CancellationToken ct)
    {
        var key = KeyOf(query);
        if (_memory.TryGetValue(key, out var data)) return data;
        var path = FilePath(key);
        if (!File.Exists(path)) return null;
        try
        {
            data = Parse(await File.ReadAllBytesAsync(path, ct));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            log.LogWarning(ex, "{Widget} {Key}: the stored file can't be read", type, key);
            return null;
        }
        return _memory.GetOrAdd(key, data); // a fetch may have been faster
    }

    /// <summary>
    /// The stored data; with none that can be shown, fetches it and waits that long. What is stored then,
    /// old or null, when that didn't help. Giving up doesn't stop the fetch.
    /// </summary>
    public async Task<TData?> ReadOrFetchAsync(TQuery query, TimeSpan wait, CancellationToken ct)
    {
        if (await ReadAsync(query, ct) is { } stored && time.GetUtcNow() - stored.FetchedAt <= shownFor) return stored;
        try { await FetchAsync(query, shownFor).WaitAsync(wait, ct); }
        catch (TimeoutException) { }
        return await ReadAsync(query, ct);
    }

    /// <summary>Why the last fetch failed, or null when it worked or there was none since the start.</summary>
    public Exception? FailureOf(TQuery query) => _failed.TryGetValue(KeyOf(query), out var failure) ? failure.Reason : null;

    /// <summary>Fetches when the stored data is missing or at least that old. A failure keeps what is stored.</summary>
    public async Task RefreshAsync(TQuery query, TimeSpan maxAge, CancellationToken ct)
    {
        await ReadAsync(query, ct);
        await FetchAsync(query, maxAge).WaitAsync(ct);
    }

    /// <summary>Forgets data fetched longer ago, and files that can't be read.</summary>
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
                log.LogWarning(ex, "Old {Widget} file {File} can't be deleted", type, path);
            }
        }
    }

    /// <summary>The running fetch of the query, a new one, or a finished task when none is due.</summary>
    private Task FetchAsync(TQuery query, TimeSpan maxAge)
    {
        var key = KeyOf(query);
        lock (_fetches)
        {
            if (_fetches.TryGetValue(key, out var running)) return running;
            var now = time.GetUtcNow();
            if (_memory.TryGetValue(key, out var data) && now - data.FetchedAt < maxAge) return Task.CompletedTask;
            if (_failed.TryGetValue(key, out var failure) && now - failure.At < Pause) return Task.CompletedTask;
            // On another thread, so that it can't finish before it is listed.
            return _fetches[key] = Task.Run(() => FetchAndStoreAsync(query, key));
        }
    }

    /// <summary>Only app shutdown cancels it: others may be waiting. It never throws.</summary>
    private async Task FetchAndStoreAsync(TQuery query, string key)
    {
        var stopping = lifetime.ApplicationStopping;
        try
        {
            var data = await FetchDataAsync(query, stopping);
            _memory[key] = data;
            _failed.TryRemove(key, out _);
            await AtomicFile.WriteAllBytesAsync(FilePath(key), JsonSerializer.SerializeToUtf8Bytes(data, JsonOptions), stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _failed[key] = (time.GetUtcNow(), ex);
            log.LogWarning(ex, "{Widget} {Key}: fetching or storing failed", type, key);
        }
        finally
        {
            lock (_fetches) _fetches.Remove(key);
        }
    }

    private static TData Parse(byte[] json) =>
        JsonSerializer.Deserialize<TData>(json, JsonOptions) ?? throw new JsonException("The file holds null.");

    private string FilePath(string key) => Path.Combine(_root, key + ".json");
}
