using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WallIServer.Imaging;
using WallIServer.Widgets;

namespace WallIServer.Boards;

/// <summary>What one device shows: components drawn in order, the last one on top.</summary>
public sealed record Board
{
    public IReadOnlyList<BoardComponent> Components { get; init; } = [];

    /// <summary>JSON rules for boards, used for the API and for <c>board.json</c>.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowOutOfOrderMetadataProperties = true, // "type" may stand anywhere in the object
    };
}

/// <summary>A box on the panel, in pixels. It may lie partly outside; that part is cut off.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TextComponent), "text")]
[JsonDerivedType(typeof(ImageComponent), "image")]
[JsonDerivedType(typeof(WidgetComponent), "widget")]
public abstract record BoardComponent
{
    public int X { get; init; }
    public int Y { get; init; }
    public int W { get; init; }
    public int H { get; init; }
}

[JsonConverter(typeof(CamelCaseEnumConverter<TextAlign>))]
public enum TextAlign { Left, Center, Right }

/// <summary>
/// Text, optionally with parameters: <c>{time}</c>, <c>{date:dd.MM.yyyy}</c>.
/// With an empty text it is a plain filled box.
/// </summary>
public sealed record TextComponent : BoardComponent
{
    public string Text { get; init; } = "";
    /// <summary>Font size in pixels.</summary>
    public int Size { get; init; } = 24;
    public bool Bold { get; init; }
    /// <summary>
    /// Soft edges in grey. Grey pixels rule out the fast refresh, so turn it off for texts that change often.
    /// </summary>
    public bool Smooth { get; init; } = true;
    public TextAlign Align { get; init; }
    /// <summary>Text level, 0 (black) to 3 (white).</summary>
    public int Level { get; init; } = Gray2.Black;
    /// <summary>Box level, or null for none. A black or white box keeps text changes fast to refresh.</summary>
    public int? Background { get; init; } = Gray2.White;
}

/// <summary>A picture from the library, fitted into the box and then rotated around the box centre.</summary>
public sealed record ImageComponent : BoardComponent
{
    public string PictureId { get; init; } = "";
    /// <summary>Clockwise, 0 to 359 degrees.</summary>
    public int Rotation { get; init; }
    [JsonConverter(typeof(CamelCaseEnumConverter<FitMode>))]
    public FitMode Fit { get; init; } = FitMode.Contain;
    public bool Dither { get; init; } = true;
}

/// <summary>A ready-made block that draws itself, such as the weather.</summary>
public sealed record WidgetComponent : BoardComponent
{
    /// <summary>The type of the widget.</summary>
    public string Widget { get; init; } = "";
    /// <summary>Box level, or null for none.</summary>
    public int? Background { get; init; } = Gray2.White;
    /// <summary>Patterns of black and white dots instead of grey, so that changes don't make the panel flash.</summary>
    public bool Dither { get; init; }
    /// <summary>The settings of this copy; those left out have their defaults.</summary>
    [JsonConverter(typeof(SettingsJsonConverter))]
    public JsonObject Settings { get; init; } = [];
}

/// <summary>Enums as camelCase names; numbers are refused.</summary>
public sealed class CamelCaseEnumConverter<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where T : struct, Enum;
