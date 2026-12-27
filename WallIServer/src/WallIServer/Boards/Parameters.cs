using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WallIServer.Scheduling;

namespace WallIServer.Boards;

[JsonConverter(typeof(CamelCaseEnumConverter<ParameterType>))]
public enum ParameterType { Time, Date }

/// <summary>A value that texts can show.</summary>
/// <param name="NextChange">
/// When the panel should wake up for the next value, or null when it needn't (<c>time</c> changes all the time).
/// </param>
public sealed record Parameter(string Name, ParameterType Type, IFormattable Value, string DefaultFormat, DateTimeOffset? NextChange = null)
{
    public string Format(string? format) =>
        Value.ToString(string.IsNullOrEmpty(format) ? DefaultFormat : format, CultureInfo.InvariantCulture);
}

/// <summary>Supplies parameters. Register another implementation to add more, e.g. from Home Assistant.</summary>
public interface IParameterSource
{
    IEnumerable<Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone);
}

/// <summary><c>time</c> and <c>date</c> in the device's time zone.</summary>
public sealed class ClockParameters : IParameterSource
{
    public IEnumerable<Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(now, timeZone).DateTime;
        yield return new Parameter("time", ParameterType.Time, TimeOnly.FromDateTime(local), "HH:mm");
        yield return new Parameter("date", ParameterType.Date, DateOnly.FromDateTime(local), "dd.MM.yyyy",
            NextChange: IntervalCalculator.LocalToUtc(local.Date.AddDays(1), timeZone));
    }
}

/// <summary>All parameters by name, ignoring case.</summary>
public sealed class ParameterCatalog(IEnumerable<IParameterSource> sources)
{
    public IReadOnlyDictionary<string, Parameter> Get(DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var result = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
            foreach (var parameter in source.Get(now, timeZone))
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
