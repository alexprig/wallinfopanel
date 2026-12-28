using System.Text.Json.Nodes;

namespace WallIServer.Widgets.Calendar;

/// <summary>How a copy of the calendar widget shows its events.</summary>
public sealed record CalendarOptions(bool TwelveHours = false, bool StrikePassed = true, bool ShowCountdown = true, bool ShowPassed = true);

/// <summary>The settings of the calendar widget. Each copy has its own; none are shared.</summary>
public static class CalendarSettings
{
    public const string Type = "calendar";

    public static IReadOnlyList<WidgetSetting> Own { get; } =
    [
        new("link", "Calendar link", SettingKind.Link, "",
            Hint: "The iCal address of a shared calendar (often ends in .ics), or the link of a public Google calendar. Anyone with the link can read the calendar."),
        new("clock", "Time format", SettingKind.Choice, "24", [new("24", "24 hours"), new("12", "12 hours")]),
        new("showCountdown", "Show the time until the next event", SettingKind.Toggle, true),
        new("showPassed", "Show passed events", SettingKind.Toggle, true, Hint: "Only where there is space left."),
        new("strikePassed", "Strike out passed events", SettingKind.Toggle, true),
    ];

    /// <summary>The link, or null when none is set.</summary>
    public static string? LinkOf(JsonObject own) => own["link"]!.GetValue<string>() is { Length: > 0 } link ? link : null;

    public static CalendarOptions OptionsOf(JsonObject own) => new(
        own["clock"]!.GetValue<string>() == "12", own["strikePassed"]!.GetValue<bool>(),
        own["showCountdown"]!.GetValue<bool>(), own["showPassed"]!.GetValue<bool>());
}
