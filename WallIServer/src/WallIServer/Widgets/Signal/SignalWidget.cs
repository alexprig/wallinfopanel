using System.Globalization;
using System.Text.Json.Nodes;
using WallIServer.Boards;

namespace WallIServer.Widgets.Signal;

/// <summary>A numeric parameter as a Wi-Fi fan or as bars, like the signal strength on a phone.</summary>
public sealed class SignalWidget : IWidget
{
    public string Type => "signal";
    public string Name => "Antenna signal strength";
    public int DefaultWidth => 64;
    public int DefaultHeight => 64;
    public string? Credit => null;
    public string? CreditUrl => null;
    public IReadOnlyList<WidgetSetting> SharedSettings => [];

    public IReadOnlyList<WidgetSetting> OwnSettings { get; } =
    [
        new("value", "Value", SettingKind.Parameter, "board.signal"),
        new("min", "Min value", SettingKind.Number, -90, Hint: "Nothing is filled at this value."),
        new("max", "Max value", SettingKind.Number, -50, Hint: "Everything is filled at this value. It may be below the min value, if lower is better."),
        new("type", "Type", SettingKind.Choice, "vertical", [new("vertical", "Vertical (Wi-Fi fan)"), new("horizontal", "Horizontal (5 bars)")]),
        new("foreground", "Foreground", SettingKind.Choice, "0",
            [new("0", "Black"), new("1", "Dark grey"), new("2", "Light grey"), new("3", "White")],
            Hint: "The panel changes black and white without flashing, but not grey."),
    ];

    public Task<PreparedWidget> PrepareAsync(WidgetContext context, CancellationToken ct)
    {
        var own = context.Own;
        double min = Number(own, "min"), max = Number(own, "max");
        var color = WidgetCanvas.Grey(int.Parse(own["foreground"]!.GetValue<string>(), CultureInfo.InvariantCulture));
        if (min == max)
            return Task.FromResult(new PreparedWidget((canvas, box) => WidgetCanvas.Message(canvas, box, "Min = max", sharp: true, color)));

        var name = own["value"]!.GetValue<string>();
        var value = ValueOf(context.Parameters, name);
        bool bars = own["type"]!.GetValue<string>() == "horizontal";
        int? filled = value is { } v ? SignalScale.Filled(v, min, max, bars ? SignalDrawing.Bars : SignalDrawing.FanParts) : null;
        return Task.FromResult(new PreparedWidget((canvas, box) =>
        {
            if (bars) SignalDrawing.DrawBars(canvas, box, filled, color);
            else SignalDrawing.DrawFan(canvas, box, filled, color);
        }, context.Parameters.GetValueOrDefault(name)?.NextChange));
    }

    /// <summary>The value of a numeric parameter, or null when it is unknown, not reported or not a number.</summary>
    internal static double? ValueOf(IReadOnlyDictionary<string, Parameter> parameters, string name) =>
        parameters.GetValueOrDefault(name) is { Type: ParameterType.Number, Value: { } value }
            ? Convert.ToDouble(value, CultureInfo.InvariantCulture)
            : null;

    // Built and parsed numbers differ in type, so GetValue<double> doesn't read all of them.
    private static double Number(JsonObject own, string name) => double.Parse(own[name]!.ToJsonString(), CultureInfo.InvariantCulture);
}

/// <summary>How much of the symbol a value fills.</summary>
public static class SignalScale
{
    /// <summary>None at <paramref name="min"/>, all at <paramref name="max"/>, rounded up in between. The two must differ.</summary>
    public static int Filled(double value, double min, double max, int parts)
    {
        double exact = (value - min) / (max - min) * parts;
        return (int)Math.Clamp(Math.Ceiling(exact - 1e-9), 0, parts); // a rounding error doesn't fill another part
    }
}
