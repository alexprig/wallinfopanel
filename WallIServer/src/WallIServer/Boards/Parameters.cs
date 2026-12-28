using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WallIServer.Scheduling;
using WallIServer.Storage;

namespace WallIServer.Boards;

[JsonConverter(typeof(CamelCaseEnumConverter<ParameterType>))]
public enum ParameterType { Time, Date, DateTime, Number, Text }

/// <summary>A value that texts can show.</summary>
/// <param name="Value">Null when it isn't known (yet).</param>
/// <param name="NextChange">
/// When the panel should wake up for the next value, or null when it needn't (<c>time</c> changes all the time).
/// </param>
public sealed partial record Parameter(string Name, ParameterType Type, object? Value, string DefaultFormat, DateTimeOffset? NextChange = null)
{
    /// <summary>.NET would really write <c>D99999999</c>, a hundred million digits.</summary>
    [GeneratedRegex(@"^[A-Za-z]\d{3,}$")]
    private static partial Regex HugePrecision();

    /// <exception cref="FormatException">The format doesn't suit the value.</exception>
    public string Format(string? format)
    {
        if (string.IsNullOrEmpty(format)) format = DefaultFormat;
        if (Value is null) return Placeholders.Missing;
        if (Value is not IFormattable value) return Value.ToString()!;
        if (HugePrecision().IsMatch(format)) throw new FormatException("The precision is too large.");
        return value.ToString(format, CultureInfo.InvariantCulture);
    }
}

/// <summary>Supplies parameters. Register another implementation to add more, e.g. from Home Assistant.</summary>
public interface IParameterSource
{
    /// <param name="device">The device whose board is drawn, or null.</param>
    IEnumerable<Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone, DeviceRecord? device);
}

/// <summary><c>time</c> and <c>date</c> in the device's time zone.</summary>
public sealed class ClockParameters : IParameterSource
{
    public IEnumerable<Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone, DeviceRecord? device)
    {
        var local = TimeZoneInfo.ConvertTime(now, timeZone).DateTime;
        yield return new Parameter("time", ParameterType.Time, TimeOnly.FromDateTime(local), "HH:mm");
        yield return new Parameter("date", ParameterType.Date, DateOnly.FromDateTime(local), "dd.MM.yyyy",
            NextChange: IntervalCalculator.LocalToUtc(local.Date.AddDays(1), timeZone));
    }
}

/// <summary>
/// <c>board.*</c>: what the panel last reported about itself. They have no <see cref="Parameter.NextChange"/>:
/// a new value only comes with a request anyway.
/// </summary>
public sealed class BoardParameters : IParameterSource
{
    public IEnumerable<Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone, DeviceRecord? device)
    {
        if (device is null) yield break;
        var latest = device.Latest;
        var battMv = latest.BattMv?.Value;
        yield return Text("board.name", latest.Name);
        yield return new Parameter("board.battery", ParameterType.Number, battMv is { } mv ? Battery.Percent(mv) : null, "0'%'");
        yield return new Parameter("board.voltage", ParameterType.Number, battMv / 1000m, "0.00' V'");
        yield return Text("board.ip", latest.Ip);
        yield return Text("board.wifi", latest.Ssid);
        yield return new Parameter("board.signal", ParameterType.Number, latest.Rssi?.Value, "0' dBm'");
        yield return Text("board.firmware", latest.Firmware);
        yield return new Parameter("board.updated", ParameterType.DateTime,
            device.Telemetry.LastSeen is { } seen ? TimeZoneInfo.ConvertTime(seen, timeZone).DateTime : null, "dd.MM. HH:mm");
    }

    private static Parameter Text(string name, Reported<string>? value) => new(name, ParameterType.Text, value?.Value, "");
}

/// <summary>All parameters by name, ignoring case.</summary>
public sealed class ParameterCatalog(IEnumerable<IParameterSource> sources)
{
    public IReadOnlyDictionary<string, Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone, DeviceRecord? device = null)
    {
        var result = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
            foreach (var parameter in source.Get(now, timeZone, device))
                result[parameter.Name] = parameter;
        return result;
    }
}

/// <summary>Placeholders in texts: <c>{name}</c> or <c>{name:format}</c>.</summary>
public static partial class Placeholders
{
    /// <summary>Shown for an unknown parameter or an unusable format.</summary>
    public const string Missing = "—";

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_.]*)(?::([^{}]+))?\}")]
    private static partial Regex Pattern();

    public static string Fill(string text, IReadOnlyDictionary<string, Parameter> parameters) =>
        Pattern().Replace(text, m =>
        {
            if (!parameters.TryGetValue(m.Groups[1].Value, out var parameter)) return Missing;
            try { return parameter.Format(m.Groups[2].Value); }
            catch (FormatException) { return Missing; }
        });

    /// <summary>The earliest <see cref="Parameter.NextChange"/> among the parameters the board shows.</summary>
    public static DateTimeOffset? NextChange(Board board, IReadOnlyDictionary<string, Parameter> parameters) =>
        board.Components.OfType<TextComponent>()
            .SelectMany(t => Pattern().Matches(t.Text))
            .Select(m => parameters.GetValueOrDefault(m.Groups[1].Value)?.NextChange)
            .Min();
}
