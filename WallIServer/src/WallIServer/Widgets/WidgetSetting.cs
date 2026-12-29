using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WallIServer.Boards;
using WallIServer.Security;

namespace WallIServer.Widgets;

[JsonConverter(typeof(CamelCaseEnumConverter<SettingKind>))]
public enum SettingKind { Choice, Flags, Place, Toggle, Links, Number, Parameter }

public sealed record SettingOption(string Value, string Label);

/// <summary>A point on Earth, chosen by name.</summary>
public sealed record Place(string Name, double Latitude, double Longitude);

/// <summary>One setting of a widget, described as data so the editor can build its form.</summary>
public sealed partial record WidgetSetting(string Name, string Label, SettingKind Kind, JsonNode? Default,
    IReadOnlyList<SettingOption>? Options = null, string? Hint = null)
{
    public const int MaxPlaceNameLength = 100;
    public const int MaxLinkLength = 1000;
    public const int MaxLinks = 10;
    public const double MaxNumber = 1e9;
    public const int MaxParameterLength = 64;

    /// <summary>A name as in a placeholder. Whether there is such a parameter is up to the widget.</summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.]*\z")]
    private static partial Regex ParameterName();

    /// <summary>What is wrong with a value, or null when it is valid.</summary>
    public string? Error(JsonNode? value) => IsValid(value) ? null : Kind switch
    {
        SettingKind.Choice => $"{Name} must be one of: {OptionValues}.",
        SettingKind.Flags => $"{Name} must list at least one of: {OptionValues}; each only once.",
        SettingKind.Place =>
            $"{Name} must be null or have a name of 1 to {MaxPlaceNameLength} characters without control characters, a latitude, a longitude and nothing else.",
        SettingKind.Toggle => $"{Name} must be true or false.",
        SettingKind.Links =>
            $"{Name} must list at most {MaxLinks} addresses that start with https://, http:// or webcal://, each with at most {MaxLinkLength} characters.",
        SettingKind.Number => $"{Name} must be a number from -1000000000 to 1000000000.",
        SettingKind.Parameter => $"{Name} must be the name of a parameter, at most {MaxParameterLength} characters.",
        _ => throw new InvalidOperationException($"Unknown setting kind {Kind}."),
    };

    private bool IsValid(JsonNode? value)
    {
        try
        {
            var json = JsonSerializer.SerializeToElement(value); // the same checks for parsed and built values
            return Kind switch
            {
                SettingKind.Choice => IsOption(json),
                SettingKind.Flags => AreFlags(json),
                SettingKind.Place => json.ValueKind == JsonValueKind.Null || IsPlace(json),
                SettingKind.Toggle => json.ValueKind is JsonValueKind.True or JsonValueKind.False,
                SettingKind.Links => json.ValueKind == JsonValueKind.Array && json.GetArrayLength() <= MaxLinks
                    ? json.EnumerateArray().All(IsLink)
                    : IsLink(json), // a single one needs no list
                SettingKind.Number => json.ValueKind == JsonValueKind.Number && Math.Abs(json.GetDouble()) <= MaxNumber,
                SettingKind.Parameter => json.ValueKind == JsonValueKind.String && json.GetString()!.Length <= MaxParameterLength
                    && ParameterName().IsMatch(json.GetString()!),
                _ => false,
            };
        }
        // A lone surrogate, such as "\ud800", can be parsed but not read or written as text.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
    }

    private string OptionValues => string.Join(", ", (Options ?? []).Select(o => o.Value));

    private bool IsOption(JsonElement json) =>
        json.ValueKind == JsonValueKind.String && (Options ?? []).Any(o => json.ValueEquals(o.Value));

    private bool AreFlags(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() == 0) return false;
        var items = json.EnumerateArray().ToList();
        return items.All(IsOption) && items.Select(i => i.GetString()).Distinct().Count() == items.Count;
    }

    /// <summary>Whether it is an address, or empty.</summary>
    private static bool IsLink(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.String) return false;
        var value = json.GetString()!;
        return value.Length == 0
            || (value.Length <= MaxLinkLength && !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
                && Uri.TryCreate(value, UriKind.Absolute, out var link) && link.Scheme is "https" or "http" or "webcal"
                && link.Host.Length > 0);
    }

    private static bool IsPlace(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object
        // Nothing else: reading a Place ignores case, so e.g. "Name" would replace "name".
        && json.EnumerateObject().All(p => p.Name is "name" or "latitude" or "longitude")
        && json.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
        && name.GetString()!.Length is >= 1 and <= MaxPlaceNameLength
        && !InputRules.HasControlCharacters(name.GetString()!)
        && IsWithin(json, "latitude", 90) && IsWithin(json, "longitude", 180);

    private static bool IsWithin(JsonElement json, string property, double limit) =>
        json.TryGetProperty(property, out var number) && number.ValueKind == JsonValueKind.Number
        && Math.Abs(number.GetDouble()) <= limit;
}
