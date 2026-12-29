namespace WallIServer.Storage;

/// <summary>Persisted state of one device (<c>devices/{id}/device.json</c>).</summary>
public sealed class DeviceRecord
{
    public const int DefaultIntervalSeconds = 900;
    public const int DefaultLowBattMv = 3300;
    /// <summary>Fast refreshes in a row before a full one; they leave faint traces that add up.</summary>
    public const int DefaultMaxFastRefreshes = 5;
    public const int HighestMaxFastRefreshes = 50;
    public const string DefaultTimeZone = "UTC";

    public required string Id { get; set; }
    public required string Name { get; set; }
    public int IntervalSeconds { get; set; } = DefaultIntervalSeconds;
    /// <summary>When set, sent as <c>X-Next-Interval</c> for one sleep.</summary>
    public int? NextIntervalSeconds { get; set; }
    /// <summary>When <see cref="NextIntervalSeconds"/> was first sent; null while it waits.</summary>
    public DateTimeOffset? NextIntervalSentAt { get; set; }
    /// <summary>Local start of the night pause, <c>HH:mm</c>, or null.</summary>
    public string? NightStart { get; set; }
    /// <summary>Local end of the night pause, <c>HH:mm</c>, or null.</summary>
    public string? NightEnd { get; set; }
    /// <summary>IANA time zone, e.g. <c>Europe/Berlin</c>.</summary>
    public string TimeZone { get; set; } = DefaultTimeZone;

    /// <summary>The time zone, or UTC when this machine doesn't know it.</summary>
    public TimeZoneInfo ResolveTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    public int LowBattMv { get; set; } = DefaultLowBattMv;
    /// <summary>The admin's limit of fast refreshes in a row, or null to use the panel's own setting.</summary>
    public int? MaxFastRefreshes { get; set; }
    /// <summary>The limit that counts: the admin's, else the panel's, else the default.</summary>
    public int EffectiveMaxFastRefreshes() => MaxFastRefreshes ?? Telemetry.MaxFast ?? DefaultMaxFastRefreshes;
    /// <summary>When set, sent as <c>X-Url</c> to move the device to a new update URL.</summary>
    public string? PendingUrl { get; set; }

    /// <summary>SHA-256 of the device token, lowercase hex. The token itself is never stored.</summary>
    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>ETag of the last drawn image as 16 hex chars (no quotes), or null when the panel never asked.</summary>
    public string? ETagHex { get; set; }
    public DateTimeOffset? ImageUpdatedAt { get; set; }
    /// <summary>Stored versions (ETag hex), oldest first; the last entry is the current image.</summary>
    public List<string> Versions { get; set; } = [];

    /// <summary>Polls in a row without a change while the panel has fast refreshes to clean up.</summary>
    public int IdlePolls { get; set; }

    public DeviceTelemetry Telemetry { get; set; } = new();

    /// <summary>What boards show as <c>{board.*}</c>: each value with the time it was last reported.</summary>
    public LatestValues Latest { get; set; } = new();
}

/// <summary>Last values reported by the device in its request headers (protocol.md §2.1).</summary>
public sealed class DeviceTelemetry
{
    public DateTimeOffset? LastSeen { get; set; }
    public string? RemoteIp { get; set; }
    public string? Firmware { get; set; }
    public int? BattMv { get; set; }
    public int? Rssi { get; set; }
    /// <summary><c>init</c> or <c>timer</c>.</summary>
    public string? Boot { get; set; }
    /// <summary>Error name (protocol.md §4) of the previous failed cycle; null when the header was absent.</summary>
    public string? LastError { get; set; }
    public string? UserAgent { get; set; }
    /// <summary>What the server answered: <c>full</c>, <c>regions</c>, <c>regions_fast</c>, <c>not_modified</c> or <c>cleanup</c>.</summary>
    public string? LastResponse { get; set; }
    /// <summary>Fast refreshes since the panel's last normal one (<c>X-Fast-Count</c>).</summary>
    public int? FastCount { get; set; }
    /// <summary>The panel's own limit of fast refreshes in a row (<c>X-Max-Fast</c>); null when missing or unusable.</summary>
    public int? MaxFast { get; set; }
    /// <summary>
    /// Why the last changed image couldn't use the fast refresh: <c>no_image</c> (the panel's image is unknown),
    /// <c>grey</c> (grey pixels changed), <c>no_count</c> (no <c>X-Fast-Count</c>) or <c>limit</c>. Otherwise null.
    /// </summary>
    public string? FullReason { get; set; }
    /// <summary>
    /// The sleep the server last asked for (seconds; longer during the night pause). Lets the
    /// admin page tell a sleeping panel from an overdue one.
    /// </summary>
    public int? LastIntervalSeconds { get; set; }
}
