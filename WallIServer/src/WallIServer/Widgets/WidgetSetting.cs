using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WallIServer.Boards;
using WallIServer.Security;

namespace WallIServer.Widgets;

[JsonConverter(typeof(CamelCaseEnumConverter<SettingKind>))]
public enum SettingKind { Choice, Flags, Place, Toggle, Link }

public sealed record SettingOption(string Value, string Label);

/// <summary>A point on Earth, chosen by name.</summary>
public sealed record Place(string Name, double Latitude, double Longitude);

/// <summary>One setting of a widget, described as data so the editor can build its form.</summary>
public sealed record WidgetSetting(string Name, string Label, SettingKind Kind, JsonNode? Default,
    IReadOnlyList<SettingOption>? Options = null, string? Hint = null)
{
    public const int MaxPlaceNameLength = 100;
    public const int MaxLinkLength = 1000;

    /// <summary>What is wrong with a value, or null when it is valid.</summary>
    public string? Error(JsonNode? value) => IsValid(value) ? null : Kind switch
    {
        SettingKind.Choice => $"{Name} must be one of: {OptionValues}.",
        SettingKind.Flags => $"{Name} must list at least one of: {OptionValues}; each only once.",
        SettingKind.Place =>
            $"{Name} must be null or have a name of 1 to {MaxPlaceNameLength} characters without control characters, a latitude, a longitude and nothing else.",
        SettingKind.Toggle => $"{Name} must be true or false.",
        SettingKind.Link =>
            $"{Name} must be empty or an address that starts with https://, http:// or webcal://, with at most {MaxLinkLength} characters.",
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
                SettingKind.Link => json.ValueKind == JsonValueKind.String && IsLink(json.GetString()!),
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

    private static bool IsLink(string value) =>
        value.Length == 0
        || (value.Length <= MaxLinkLength && !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
            && Uri.TryCreate(value, UriKind.Absolute, out var link) && link.Scheme is "https" or "http" or "webcal"
            && link.Host.Length > 0);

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
