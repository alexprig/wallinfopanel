using System.Text.Json.Nodes;

namespace WallIServer.Widgets;

/// <summary>The widgets the server has, and the rules for their settings.</summary>
public sealed class WidgetCatalog(IEnumerable<IWidget> widgets)
{
    private readonly Dictionary<string, IWidget> _byType = widgets.ToDictionary(w => w.Type, StringComparer.Ordinal);

    public IReadOnlyCollection<IWidget> All => _byType.Values;

    public IWidget? Find(string type) => _byType.GetValueOrDefault(type);

    /// <summary>
    /// Checks the given values; settings left out are fine. Error keys are <c>{keyPrefix}.{name}</c>,
    /// or just the name without a prefix.
    /// </summary>
    public static Dictionary<string, string[]> Validate(IReadOnlyList<WidgetSetting> settings, JsonObject values, string keyPrefix)
    {
        var errors = new Dictionary<string, string[]>();
        foreach (var (name, value) in values)
        {
            var setting = settings.FirstOrDefault(s => s.Name == name);
            var error = setting is null ? $"Unknown setting '{name}'." : setting.Error(value);
            if (error is not null) errors[keyPrefix.Length == 0 ? name : $"{keyPrefix}.{name}"] = [error];
        }
        return errors;
    }

    /// <summary>
    /// A copy with every setting, in the order of the settings. A missing or invalid value becomes the
    /// default, and unknown names are dropped.
    /// </summary>
    public static JsonObject WithDefaults(IReadOnlyList<WidgetSetting> settings, JsonObject values)
    {
        var result = new JsonObject();
        foreach (var setting in settings)
        {
            var given = values.TryGetPropertyValue(setting.Name, out var value) && setting.Error(value) is null;
            result[setting.Name] = (given ? value : setting.Default)?.DeepClone(); // a node has only one parent
        }
        return result;
    }
}
