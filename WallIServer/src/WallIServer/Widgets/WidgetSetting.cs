using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WallIServer.Boards;

namespace WallIServer.Widgets;

[JsonConverter(typeof(CamelCaseEnumConverter<SettingKind>))]
public enum SettingKind { Choice, Flags, Place }

public sealed record SettingOption(string Value, string Label);

/// <summary>A point on Earth, chosen by name.</summary>
public sealed record Place(string Name, double Latitude, double Longitude);

/// <summary>One setting of a widget, described as data so the editor can build its form.</summary>
public sealed record WidgetSetting(string Name, string Label, SettingKind Kind, JsonNode? Default,
    IReadOnlyList<SettingOption>? Options = null, string? Hint = null)
{
    public const int MaxPlaceNameLength = 100;

    /// <summary>What is wrong with a value, or null when it is valid.</summary>
    public string? Error(JsonNode? value)
    {
        var json = JsonSerializer.SerializeToElement(value); // the same checks for parsed and built values
        return Kind switch
        {
            SettingKind.Choice => IsOption(json) ? null : $"{Name} must be one of: {OptionValues}.",
            SettingKind.Flags => AreFlags(json) ? null : $"{Name} must list at least one of: {OptionValues}; each only once.",
            SettingKind.Place => json.ValueKind == JsonValueKind.Null || IsPlace(json) ? null
                : $"{Name} must be null or have a name of 1 to {MaxPlaceNameLength} characters, a latitude and a longitude.",
            _ => throw new InvalidOperationException($"Unknown setting kind {Kind}."),
        };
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

    private static bool IsPlace(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object
        && json.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
        && name.GetString()!.Length is >= 1 and <= MaxPlaceNameLength
        && IsWithin(json, "latitude", 90) && IsWithin(json, "longitude", 180);

    private static bool IsWithin(JsonElement json, string property, double limit) =>
        json.TryGetProperty(property, out var number) && number.ValueKind == JsonValueKind.Number
        && Math.Abs(number.GetDouble()) <= limit;
}
