using WallIServer.Boards;
using WallIServer.Scheduling;
using WallIServer.Security;
using WallIServer.Storage;

namespace WallIServer.Endpoints;

/// <summary>Admin API (protocol.md §5), guarded by <c>X-Api-Key</c>.</summary>
public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/devices")
            .AddEndpointFilter<AdminApiKeyFilter>()
            .WithTags("Admin")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        g.MapGet("/", ListAsync)
            .WithName("ListDevices").WithSummary("List devices with telemetry (tokens are never returned).");
        g.MapPost("/", CreateAsync)
            .WithName("CreateDevice").WithSummary("Create a device. The token is returned only in this response.")
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);
        g.MapGet("/{id}", GetAsync)
            .WithName("GetDevice").ProducesProblem(StatusCodes.Status404NotFound);
        g.MapPut("/{id}", UpdateAsync)
            .WithName("UpdateDevice").WithSummary("Update settings. Omitted fields stay; \"\" clears nightStart/nightEnd/pendingUrl.")
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);
        g.MapDelete("/{id}", DeleteAsync)
            .WithName("DeleteDevice").ProducesProblem(StatusCodes.Status404NotFound);
        g.MapPost("/{id}/token", RotateTokenAsync)
            .WithName("RotateToken").WithSummary("Issue a new token; the old one stops working.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        g.MapGet("/{id}/history", HistoryAsync)
            .WithName("GetDeviceHistory").WithSummary("What the panel reported, oldest first. Query: days = 1 … 30 (default 7).")
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    /// <param name="Battery">Charge in percent, worked out from <paramref name="BattMv"/>.</param>
    public sealed record HistoryResponse(DateTimeOffset Time, string? Name, int? BattMv, int? Battery, string? Ip, string? Ssid,
        int? Rssi, string? Firmware, int? SleepSeconds)
    {
        public static HistoryResponse From(HistoryEntry e) => new(e.Time, e.Values.Name, e.Values.BattMv,
            e.Values.BattMv is { } mv ? Storage.Battery.Percent(mv) : null, e.Values.Ip, e.Values.Ssid, e.Values.Rssi,
            e.Values.Firmware, e.SleepSeconds);
    }

    private static async Task<IResult> HistoryAsync(string id, DeviceStore store, HistoryStore history, TimeProvider time, CancellationToken ct, int days = 7)
    {
        if (!DeviceStore.IsValidId(id)) return DeviceNotFound(id);
        if (days is < 1 or > HistoryStore.Days)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["days"] = [$"days must be 1 … {HistoryStore.Days}."] });
        using (await store.AcquireAsync(id, ct))
        {
            if (await store.LoadAsync(id, ct) is null) return DeviceNotFound(id);
            var entries = await history.ReadAsync(id, time.GetUtcNow().AddDays(-days), ct);
            return Results.Ok(entries.Select(HistoryResponse.From).ToList());
        }
    }

    private static async Task<IResult> ListAsync(DeviceStore store, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var devices = await store.ListAsync(ct);
        return Results.Ok(devices.Select(d => DeviceResponse.From(d, now)).ToList());
    }

    private static async Task<IResult> CreateAsync(DeviceRequest? body, DeviceStore store, PictureStore pictures,
        DefaultBoard defaultBoard, TimeProvider time, ILogger<DefaultBoard> log, CancellationToken ct)
    {
        if (body is null) return BodyRequired();
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrEmpty(body.Id)) errors["id"] = ["id is required."];
        else if (!DeviceStore.IsValidId(body.Id)) errors["id"] = ["id must match ^[a-z0-9-]{1,32}$."];

        var now = time.GetUtcNow();
        var record = new DeviceRecord
        {
            Id = body.Id ?? "",
            Name = body.Id ?? "",
            TokenHash = "",
            CreatedAt = now,
            UpdatedAt = now,
        };
        ApplyAndValidate(record, body, errors);
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var token = Tokens.Generate();
        record.TokenHash = Tokens.Hash(token);
        using (await pictures.LockReferencesAsync(ct))
        using (await store.AcquireAsync(record.Id, ct))
        {
            if (await store.LoadAsync(record.Id, ct) is not null)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict",
                    detail: $"Device '{record.Id}' already exists.");
            try
            {
                await store.SaveBoardAsync(record.Id, await defaultBoard.CreateAsync(now, ct), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Device {Id}: no default board, it starts with an empty one", record.Id);
            }
            await store.SaveAsync(record, ct);
        }
        return Results.Created($"/api/devices/{record.Id}", new CreateDeviceResponse(DeviceResponse.From(record, now), token));
    }

    private static async Task<IResult> GetAsync(string id, DeviceStore store, TimeProvider time, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return DeviceNotFound(id);
        using (await store.AcquireAsync(id, ct))
        {
            var d = await store.LoadAsync(id, ct);
            return d is null ? DeviceNotFound(id) : Results.Ok(DeviceResponse.From(d, time.GetUtcNow()));
        }
    }

    private static async Task<IResult> UpdateAsync(string id, DeviceRequest? body, DeviceStore store, TimeProvider time, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return DeviceNotFound(id);
        if (body is null) return BodyRequired();
        using (await store.AcquireAsync(id, ct))
        {
            var d = await store.LoadAsync(id, ct);
            if (d is null) return DeviceNotFound(id);

            var errors = new Dictionary<string, string[]>();
            if (body.Id is not null && body.Id != id) errors["id"] = ["id can't be changed."];
            ApplyAndValidate(d, body, errors);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var now = time.GetUtcNow();
            d.UpdatedAt = now;
            await store.SaveAsync(d, ct);
            return Results.Ok(DeviceResponse.From(d, now));
        }
    }

    private static async Task<IResult> DeleteAsync(string id, DeviceStore store, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return DeviceNotFound(id);
        using (await store.AcquireAsync(id, ct))
        {
            return store.Delete(id) ? Results.NoContent() : DeviceNotFound(id);
        }
    }

    private static async Task<IResult> RotateTokenAsync(string id, DeviceStore store, TimeProvider time, CancellationToken ct)
    {
        if (!DeviceStore.IsValidId(id)) return DeviceNotFound(id);
        using (await store.AcquireAsync(id, ct))
        {
            var d = await store.LoadAsync(id, ct);
            if (d is null) return DeviceNotFound(id);
            var token = Tokens.Generate();
            d.TokenHash = Tokens.Hash(token);
            d.UpdatedAt = time.GetUtcNow();
            await store.SaveAsync(d, ct);
            return Results.Ok(new TokenResponse(token));
        }
    }

    /// <summary>Validates <paramref name="req"/> and applies the valid fields to <paramref name="d"/>.</summary>
    internal static void ApplyAndValidate(DeviceRecord d, DeviceRequest req, Dictionary<string, string[]> errors)
    {
        if (req.Name is not null)
        {
            var name = req.Name.Trim();
            if (name.Length is < 1 or > 64) errors["name"] = ["name must be 1–64 characters."];
            else if (InputRules.HasControlCharacters(name)) errors["name"] = ["name must not contain control characters."];
            else d.Name = name;
        }

        if (req.IntervalSeconds is { } interval)
        {
            if (interval is < IntervalCalculator.MinInterval or > IntervalCalculator.MaxInterval)
                errors["intervalSeconds"] = ["intervalSeconds must be between 180 and 86400."];
            else d.IntervalSeconds = interval;
        }

        if (req.NextIntervalSeconds is { } next)
        {
            if (next != 0 && next is < IntervalCalculator.MinInterval or > IntervalCalculator.MaxInterval)
                errors["nextIntervalSeconds"] = ["nextIntervalSeconds must be between 180 and 86400, or 0 to cancel."];
            else
            {
                d.NextIntervalSeconds = next == 0 ? null : next;
                d.NextIntervalSentAt = null;
            }
        }

        if (req.LowBattMv is { } lowBatt)
        {
            if (lowBatt is < 2800 or > 4200) errors["lowBattMv"] = ["lowBattMv must be between 2800 and 4200."];
            else d.LowBattMv = lowBatt;
        }

        if (req.MaxFastRefreshes is { } maxFast)
        {
            if (maxFast is < 0 or > DeviceRecord.HighestMaxFastRefreshes)
                errors["maxFastRefreshes"] = ["maxFastRefreshes must be between 1 and 50, or 0 to use the panel's setting."];
            else d.MaxFastRefreshes = maxFast == 0 ? null : maxFast;
        }

        if (req.TimeZone is not null)
        {
            if (!InputRules.IsTimeZoneId(req.TimeZone)) errors["timeZone"] = ["timeZone must be an IANA id such as Europe/Berlin."];
            else if (!TimeZoneExists(req.TimeZone)) errors["timeZone"] = [$"Unknown time zone '{req.TimeZone}'. Use an IANA id such as Europe/Berlin."];
            else d.TimeZone = req.TimeZone;
        }

        string? nightStart = d.NightStart, nightEnd = d.NightEnd;
        if (req.NightStart is not null)
        {
            if (req.NightStart.Length == 0) nightStart = null;
            else if (!IntervalCalculator.TryParseTime(req.NightStart, out _)) errors["nightStart"] = ["nightStart must be HH:mm (00:00–23:59)."];
            else nightStart = req.NightStart;
        }
        if (req.NightEnd is not null)
        {
            if (req.NightEnd.Length == 0) nightEnd = null;
            else if (!IntervalCalculator.TryParseTime(req.NightEnd, out _)) errors["nightEnd"] = ["nightEnd must be HH:mm (00:00–23:59)."];
            else nightEnd = req.NightEnd;
        }
        if (!errors.ContainsKey("nightStart") && !errors.ContainsKey("nightEnd"))
        {
            if ((nightStart is null) != (nightEnd is null))
                errors[nightStart is null ? "nightStart" : "nightEnd"] = ["nightStart and nightEnd must be set together."];
            else if (nightStart is not null && nightStart == nightEnd)
                errors["nightEnd"] = ["nightEnd must differ from nightStart."];
            else
            {
                d.NightStart = nightStart;
                d.NightEnd = nightEnd;
            }
        }

        if (req.PendingUrl is not null)
        {
            if (req.PendingUrl.Length == 0) d.PendingUrl = null;
            else if (!InputRules.IsUpdateUrl(req.PendingUrl))
                errors["pendingUrl"] = ["pendingUrl must be an absolute URL starting with http://, at most 160 characters, without spaces or non-ASCII characters."];
            else d.PendingUrl = req.PendingUrl;
        }
    }

    private static bool TimeZoneExists(string id)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    internal static IResult DeviceNotFound(string id) =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: $"Device '{id}' does not exist.");

    private static IResult BodyRequired() =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Bad request", detail: "A JSON body is required.");
}
