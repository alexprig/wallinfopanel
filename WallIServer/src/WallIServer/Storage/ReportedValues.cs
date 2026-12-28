using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WallIServer.Storage;

/// <summary>
/// What a panel reports about itself in one request (protocol.md §2.1).
/// Null: not reported, or not usable.
/// </summary>
public sealed record ReportedValues
{
    private const int MaxNameBytes = 32;
    /// <summary>A lower reading means that no battery is wired to the ADC.</summary>
    private const int MinBattMv = 1000;
    private const int MaxBattMv = 15000;

    /// <summary>The name saved on the panel, not the one of the admin page.</summary>
    public string? Name { get; init; }
    public int? BattMv { get; init; }
    public string? Ip { get; init; }
    public string? Ssid { get; init; }
    public int? Rssi { get; init; }
    public string? Firmware { get; init; }

    public static ReportedValues Parse(IHeaderDictionary headers) => new()
    {
        Name = DecodeName(headers["X-Name"].ToString()),
        BattMv = ParseInt(headers["X-Batt-mV"].ToString(), MinBattMv, MaxBattMv),
        Ip = ParseIp(headers["X-Ip"].ToString()),
        Ssid = DecodeName(headers["X-Ssid"].ToString()),
        Rssi = ParseInt(headers["X-Rssi"].ToString(), -120, -1),
        Firmware = CleanText(headers["X-Fw"].ToString(), 32),
    };

    /// <summary>The printable ASCII characters of a header, at most <paramref name="max"/>; null when none are left.</summary>
    internal static string? CleanText(string value, int max)
    {
        var clean = string.Concat(value.Where(c => c is >= ' ' and <= '~').Take(max));
        return string.IsNullOrWhiteSpace(clean) ? null : clean;
    }

    private static int? ParseInt(string value, int min, int max) =>
        int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max ? v : null;

    private static string? ParseIp(string value) =>
        IPAddress.TryParse(value, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
            && ip.ToString() == value && !ip.Equals(IPAddress.Any) ? value : null;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Percent-encoded UTF-8. Stricter than the framework's decoders, which keep broken escapes as text.</summary>
    private static string? DecodeName(string value)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] is < ' ' or > '~') return null;
            if (value[i] != '%')
            {
                bytes.Add((byte)value[i]);
                continue;
            }
            if (i + 2 >= value.Length || !char.IsAsciiHexDigit(value[i + 1]) || !char.IsAsciiHexDigit(value[i + 2])) return null;
            bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
            i += 2;
        }
        if (bytes.Count > MaxNameBytes) return null;
        try
        {
            var text = StrictUtf8.GetString([.. bytes]);
            return string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) ? null : text;
        }
        catch (DecoderFallbackException) { return null; }
    }
}

/// <summary>A value with the time of the request that brought it.</summary>
public sealed record Reported<T>(T Value, DateTimeOffset At);

/// <summary>The latest value of each kind. One that a request leaves out keeps its older value and time.</summary>
public sealed class LatestValues
{
    public Reported<string>? Name { get; set; }
    public Reported<int>? BattMv { get; set; }
    public Reported<string>? Ip { get; set; }
    public Reported<string>? Ssid { get; set; }
    public Reported<int>? Rssi { get; set; }
    public Reported<string>? Firmware { get; set; }

    public void Update(ReportedValues values, DateTimeOffset at)
    {
        if (values.Name is { } name) Name = new(name, at);
        if (values.BattMv is { } battMv) BattMv = new(battMv, at);
        if (values.Ip is { } ip) Ip = new(ip, at);
        if (values.Ssid is { } ssid) Ssid = new(ssid, at);
        if (values.Rssi is { } rssi) Rssi = new(rssi, at);
        if (values.Firmware is { } firmware) Firmware = new(firmware, at);
    }
}

/// <summary>Charge of a Li-ion cell from its voltage.</summary>
public static class Battery
{
    private static readonly (int Mv, int Percent)[] Curve =
    [
        (3000, 0), (3450, 5), (3680, 10), (3740, 20), (3770, 30), (3790, 40),
        (3820, 50), (3870, 60), (3920, 70), (3980, 80), (4060, 90), (4200, 100),
    ];

    /// <summary>0 … 100 in steps of 5, so that small changes of the voltage don't redraw a board.</summary>
    public static int Percent(int mv)
    {
        if (mv <= Curve[0].Mv) return 0;
        for (int i = 1; i < Curve.Length; i++)
        {
            var (low, high) = (Curve[i - 1], Curve[i]);
            if (mv > high.Mv) continue;
            var exact = low.Percent + (double)(mv - low.Mv) * (high.Percent - low.Percent) / (high.Mv - low.Mv);
            return (int)Math.Round(exact / 5, MidpointRounding.AwayFromZero) * 5;
        }
        return 100;
    }
}
