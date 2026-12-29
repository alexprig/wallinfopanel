using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Scheduling;
using WallIServer.Security;
using WallIServer.Storage;

namespace WallIServer.Endpoints;

/// <summary><c>GET /api/panel/{deviceId}</c> — the device update endpoint (protocol.md §2).</summary>
public static class PanelEndpoint
{
    public const string FormatGray2 = "gray2";

    public static IEndpointRouteBuilder MapPanelEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/panel/{deviceId}", HandleAsync)
            .WithName("GetPanelImage")
            .WithTags("Device")
            .WithSummary("Device update call: draws the board and returns 304, the changed regions or the full gray2 image, plus parameter headers.")
            .ExcludeFromDescription(); // binary protocol endpoint; documented in protocol.md
        return app;
    }

    internal static async Task HandleAsync(
        string deviceId,
        HttpContext http,
        DeviceStore store,
        BoardService boards,
        HistoryStore history,
        TimeProvider time,
        IOptions<WallIServerOptions> options,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var log = loggerFactory.CreateLogger("WallIServer.Panel");
        var response = http.Response;
        response.Headers.CacheControl = "no-cache";

        // Unknown device, invalid id and wrong token all get the same 401, so device ids
        // can't be discovered without a valid token (protocol.md §2.2). Every rejection does the
        // same token work and is padded to a minimum duration, so timing doesn't tell them apart.
        var started = Stopwatch.GetTimestamp();
        var presented = GetBearerToken(http.Request);
        if (!DeviceStore.IsValidId(deviceId))
        {
            Tokens.Verify(presented, DummyTokenHash);
            await RejectAsync(response, started, ct);
            return;
        }

        using var deviceLock = await store.AcquireAsync(deviceId, ct);
        var device = await store.LoadAsync(deviceId, ct);
        var tokenOk = Tokens.Verify(presented, device?.TokenHash ?? DummyTokenHash); // always runs
        if (device is null || !tokenOk)
        {
            // Release the lock BEFORE the padding delay: rejected requests must never block a real
            // device that shares the lock stripe. (Release is idempotent; `using` is then a no-op.)
            deviceLock.Dispose();
            log.LogWarning("Device {DeviceId}: rejected (unknown device or wrong token) from {RemoteIp}",
                deviceId, http.Connection.RemoteIpAddress);
            await RejectAsync(response, started, ct);
            return;
        }

        var now = time.GetUtcNow();
        RecordTelemetry(device, http, now);
        var reported = ReportedValues.Parse(http.Request.Headers);
        device.Latest.Update(reported, now);
        ClearPendingUrlIfReached(device, http.Request);
        ClearUsedNextInterval(device, now);

        // Read the image the panel shows before storing the new one, which may prune it.
        string? shownHex = null;
        byte[]? shown = null;
        foreach (var candidate in ETag.ParseIfNoneMatch(http.Request.Headers.IfNoneMatch.ToString()))
        {
            if (!device.Versions.Contains(candidate)) continue;
            shown = await store.ReadVersionAsync(deviceId, candidate, ct);
            if (shown is null) continue;
            shownHex = candidate;
            break;
        }

        RenderedBoard drawn;
        try
        {
            drawn = await boards.RenderAsync(device, await store.LoadBoardAsync(deviceId, ct), mayWait: false, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            log.LogError(ex, "Device {DeviceId}: board can't be read, sending the last image", deviceId);
            var lastImage = device.ETagHex is null ? null : await store.ReadVersionAsync(deviceId, device.ETagHex, ct);
            drawn = new RenderedBoard(lastImage ?? Gray2.CreateWhiteBody(), null);
        }
        var currentHex = await store.AddVersionAsync(device, drawn.Body, now, ct);
        var answer = Decide(device, shown, drawn.Body, options.Value.RegionMaxRatio);
        device.Telemetry.LastResponse = answer.Name;
        device.Telemetry.FullReason = answer.FullReason;
        WriteParameterHeaders(response, device, drawn.NextChange, now);
        await store.SaveAsync(device, ct);
        try
        {
            await history.AppendAsync(deviceId, new HistoryEntry(now, reported, device.Telemetry.LastIntervalSeconds), ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogError(ex, "Device {DeviceId}: history can't be written", deviceId);
        }

        response.Headers.ETag = ETag.Quote(currentHex);
        if (answer.Refresh is not null) response.Headers["X-Refresh"] = answer.Refresh;
        if (answer.Regions is null)
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        if (answer.Regions.Count == 0)
        {
            await WriteBody(response, drawn.Body, ct);
            return;
        }
        response.Headers["X-Base"] = ETag.Quote(shownHex!);
        response.Headers["X-Regions"] = Gray2Regions.ToHeaderValue(answer.Regions);
        await WriteBody(response, Gray2Regions.Extract(drawn.Body, answer.Regions), ct);
    }

    /// <summary>Polls without a change before a normal redraw removes the traces of earlier fast ones.</summary>
    internal const int IdlePollsBeforeCleanup = 4;

    /// <param name="Regions">Null: nothing to send. Empty: the full image.</param>
    /// <param name="Refresh"><c>X-Refresh</c>: <c>fast</c>, <c>full</c>, or null for no redraw.</param>
    /// <param name="FullReason">See <see cref="DeviceTelemetry.FullReason"/>.</param>
    private sealed record Answer(string Name, IReadOnlyList<Gray2Region>? Regions, string? Refresh, string? FullReason = null);

    private static Answer Decide(DeviceRecord device, byte[]? shown, byte[] current, double regionMaxRatio)
    {
        if (shown is not null && shown.AsSpan().SequenceEqual(current))
        {
            device.IdlePolls = device.Telemetry.FastCount > 0 ? device.IdlePolls + 1 : 0;
            if (device.IdlePolls < IdlePollsBeforeCleanup) return new("not_modified", null, null);
            device.IdlePolls = 0;
            return new("cleanup", null, "full");
        }

        device.IdlePolls = 0;
        if (shown is null) return new("full", [], "full", "no_image");

        string? fullReason =
            !Gray2Regions.IsFastEligible(shown, current) ? "grey"
            : device.Telemetry.FastCount is not >= 0 ? "no_count" // such a panel gets normal refreshes only
            : device.Telemetry.FastCount >= device.EffectiveMaxFastRefreshes() ? "limit"
            : null;
        var regions = Gray2Regions.Diff(shown, current);
        if (fullReason is null) return new("regions_fast", regions, "fast"); // always as regions: they need the image the panel has
        return Gray2Regions.TotalLength(regions) <= regionMaxRatio * Gray2.BodySize
            ? new("regions", regions, "full", fullReason)
            : new("full", [], "full", fullReason);
    }

    private static void WriteParameterHeaders(HttpResponse response, DeviceRecord device, DateTimeOffset? nextChange, DateTimeOffset nowUtc)
    {
        response.Headers["X-Interval"] = device.IntervalSeconds.ToString(CultureInfo.InvariantCulture);
        var oneTime = OneTimeInterval(device, nextChange, nowUtc);
        if (oneTime is { } next) response.Headers["X-Next-Interval"] = next.ToString(CultureInfo.InvariantCulture);
        if (device.NextIntervalSeconds is not null) device.NextIntervalSentAt ??= nowUtc; // saved by the caller
        device.Telemetry.LastIntervalSeconds = oneTime ?? device.IntervalSeconds;
        response.Headers["X-Low-Batt-mV"] = device.LowBattMv.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(device.PendingUrl))
            response.Headers["X-Url"] = device.PendingUrl;
    }

    internal static int? OneTimeInterval(DeviceRecord device, DateTimeOffset? nextChange, DateTimeOffset nowUtc)
    {
        TimeOnly? start = IntervalCalculator.TryParseTime(device.NightStart, out var s) ? s : null;
        TimeOnly? end = IntervalCalculator.TryParseTime(device.NightEnd, out var e) ? e : null;
        return IntervalCalculator.OneTime(nowUtc, device.IntervalSeconds, device.NextIntervalSeconds, nextChange,
            start, end, device.ResolveTimeZone());
    }

    private static void RecordTelemetry(DeviceRecord device, HttpContext http, DateTimeOffset now)
    {
        var h = http.Request.Headers;
        var t = device.Telemetry;
        t.LastSeen = now;
        t.RemoteIp = http.Connection.RemoteIpAddress?.ToString();
        t.Firmware = ReportedValues.CleanText(h["X-Fw"].ToString(), 32);
        t.BattMv = ParseInt(h["X-Batt-mV"].ToString());
        t.Rssi = ParseInt(h["X-Rssi"].ToString());
        t.FastCount = ParseInt(h["X-Fast-Count"].ToString());
        t.MaxFast = ParseInt(h["X-Max-Fast"].ToString()) is >= 1 and <= DeviceRecord.HighestMaxFastRefreshes and var max ? max : null;
        t.Boot = ReportedValues.CleanText(h["X-Boot"].ToString(), 16);
        t.LastError = ReportedValues.CleanText(h["X-Last-Error"].ToString(), 32);
        t.UserAgent = ReportedValues.CleanText(h.UserAgent.ToString(), 64);
    }

    /// <summary>
    /// The server can't see whether the device adopted <c>X-Url</c>, except when the new URL points back to this
    /// server: a request arriving at exactly the pending URL proves the move worked, so stop sending it.
    /// </summary>
    private static void ClearPendingUrlIfReached(DeviceRecord device, HttpRequest request)
    {
        if (string.IsNullOrEmpty(device.PendingUrl)) return;
        var requested = $"{request.Scheme}://{request.Host}{request.PathBase}{request.Path}";
        if (string.Equals(requested.TrimEnd('/'), device.PendingUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            device.PendingUrl = null;
    }

    /// <summary>Longer than one wake, shorter than the shortest sleep: a later poll is a new wake.</summary>
    private static readonly TimeSpan SameWake = TimeSpan.FromSeconds(120);

    /// <summary>
    /// A one-time interval is used up when the panel wakes again without reporting an error. Until then it is
    /// sent again, because the panel may retry in the same wake or lose the answer.
    /// </summary>
    private static void ClearUsedNextInterval(DeviceRecord device, DateTimeOffset now)
    {
        if (device.NextIntervalSentAt is not { } sentAt || now - sentAt < SameWake || device.Telemetry.LastError is not null) return;
        device.NextIntervalSeconds = null;
        device.NextIntervalSentAt = null;
    }

    private static string? GetBearerToken(HttpRequest request)
    {
        var auth = request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        return auth.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? auth[prefix.Length..].Trim() : null;
    }

    private static async Task WriteBody(HttpResponse response, byte[] body, CancellationToken ct)
    {
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "application/octet-stream";
        response.ContentLength = body.Length;
        response.Headers["X-Format"] = FormatGray2;
        await response.Body.WriteAsync(body, ct);
    }

    /// <summary>Hash no real token produces (all zeros), used so unknown devices cost the same as known ones.</summary>
    private static readonly string DummyTokenHash = new('0', 64);

    /// <summary>Minimum time before any 401 is sent: hides lookup timing and slows token guessing.</summary>
    internal static readonly TimeSpan MinRejectDuration = TimeSpan.FromMilliseconds(250);

    private static async Task RejectAsync(HttpResponse response, long startedTimestamp, CancellationToken ct)
    {
        var remaining = MinRejectDuration - Stopwatch.GetElapsedTime(startedTimestamp);
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
        response.StatusCode = StatusCodes.Status401Unauthorized;
        response.Headers.WWWAuthenticate = "Bearer";
    }

    private static int? ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}
