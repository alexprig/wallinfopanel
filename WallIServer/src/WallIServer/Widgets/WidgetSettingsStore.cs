using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WallIServer.Storage;

namespace WallIServer.Widgets;

/// <summary>The shared settings of the widgets: <c>widgets/{type}.json</c> under <c>DataDirectory</c>.</summary>
public sealed class WidgetSettingsStore(DeviceStore devices, ILogger<WidgetSettingsStore> log)
{
    /// <summary>JSON rules for settings, used for the API and for the files.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new SettingsJsonConverter() },
    };

    private readonly string _root = Path.Combine(devices.DataRoot, "widgets");

    /// <summary>The saved values with defaults filled in. A damaged file counts as no file.</summary>
    public async Task<JsonObject> LoadAsync(IWidget widget, CancellationToken ct = default)
    {
        var values = await ReadAsync(widget, ct);
        var errors = WidgetCatalog.Validate(widget.SharedSettings, values, "");
        if (errors.Count > 0)
            log.LogError("Widget {Widget}: invalid shared settings, using the defaults for: {Settings}",
                widget.Type, string.Join(", ", errors.Keys));
        return WidgetCatalog.WithDefaults(widget.SharedSettings, values);
    }

    public Task SaveAsync(IWidget widget, JsonObject values, CancellationToken ct = default) =>
        AtomicFile.WriteAllBytesAsync(FilePath(widget), JsonSerializer.SerializeToUtf8Bytes(values, JsonOptions), ct);

    private async Task<JsonObject> ReadAsync(IWidget widget, CancellationToken ct)
    {
        var path = FilePath(widget);
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<JsonObject>(await File.ReadAllBytesAsync(path, ct), JsonOptions)
                ?? throw new JsonException("The file holds null.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            log.LogError(ex, "Widget {Widget}: the shared settings can't be read, using the defaults", widget.Type);
            return [];
        }
    }

    private string FilePath(IWidget widget) => Path.Combine(_root, widget.Type + ".json");
}

/// <summary>
/// Reads a settings object, refusing a name given twice: a <see cref="JsonObject"/> accepts that at first
/// and throws only when it is used.
/// </summary>
public sealed class SettingsJsonConverter : JsonConverter<JsonObject>
{
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    public override JsonObject Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        try
        {
            if (JsonNode.Parse(document.RootElement.GetRawText(), documentOptions: Strict) is JsonObject settings)
                return settings;
        }
        catch (JsonException) { } // thrown again below, so the serializer adds where it happened
        throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, JsonObject value, JsonSerializerOptions options) =>
        value.WriteTo(writer, options);
}
