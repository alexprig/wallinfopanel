using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WallIServer.Storage;

/// <param name="SleepSeconds">The sleep the server asked for; tells a night pause from missed updates.</param>
public sealed record HistoryEntry(DateTimeOffset Time, ReportedValues Values, int? SleepSeconds);

/// <summary>
/// What the panels reported in the last <see cref="Days"/> days: <c>devices/{id}/history/{yyyy-MM-dd}.jsonl</c>,
/// one line per request, one file per UTC day. Callers hold the device's lock.
/// </summary>
public sealed class HistoryStore(DeviceStore devices)
{
    public const int Days = 30;
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Adds an entry. The first one of a day also deletes the files that are too old.</summary>
    public async Task AppendAsync(string id, HistoryEntry entry, CancellationToken ct = default)
    {
        var dir = devices.HistoryDir(id);
        var today = DateOnly.FromDateTime(entry.Time.UtcDateTime);
        var path = Path.Combine(dir, today.ToString(DateFormat, CultureInfo.InvariantCulture) + ".jsonl");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(dir);
            foreach (var (file, date) in Files(dir))
                if (date < today.AddDays(-Days)) File.Delete(file);
        }
        // The line break comes first, so a line cut off by a power loss doesn't damage the next one.
        await File.AppendAllTextAsync(path, "\n" + JsonSerializer.Serialize(entry, JsonOptions), Encoding.UTF8, ct);
    }

    /// <summary>The entries since <paramref name="since"/>, oldest first, without damaged lines.</summary>
    public async Task<IReadOnlyList<HistoryEntry>> ReadAsync(string id, DateTimeOffset since, CancellationToken ct = default)
    {
        var result = new List<HistoryEntry>();
        var dir = devices.HistoryDir(id);
        if (!Directory.Exists(dir)) return result;
        var firstDay = DateOnly.FromDateTime(since.UtcDateTime);
        foreach (var (file, _) in Files(dir).Where(f => f.Date >= firstDay).OrderBy(f => f.Date))
            foreach (var line in await File.ReadAllLinesAsync(file, ct))
                if (ParseLine(line) is { } entry && entry.Time >= since) result.Add(entry);
        return result;
    }

    private static IEnumerable<(string File, DateOnly Date)> Files(string dir)
    {
        foreach (var file in Directory.GetFiles(dir, "*.jsonl"))
            if (DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                yield return (file, date);
    }

    private static HistoryEntry? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try { return JsonSerializer.Deserialize<HistoryEntry>(line, JsonOptions) is { Values: not null } entry ? entry : null; }
        catch (JsonException) { return null; }
    }
}
