using System.Text.Json.Nodes;

namespace WallIServer.Widgets.Calendar;

/// <summary>How a copy of the calendar widget shows its events.</summary>
public sealed record CalendarOptions(bool TwelveHours = false, bool StrikePassed = true, bool ShowCountdown = true, bool ShowPassed = true,
    bool ShowUpcoming = true);

/// <summary>The settings of the calendar widget. Each copy has its own; none are shared.</summary>
public static class CalendarSettings
{
    public const string Type = "calendar";

    public static IReadOnlyList<WidgetSetting> Own { get; } =
    [
        new("link", "Calendar links", SettingKind.Links, new JsonArray(),
            Hint: "The iCal addresses of shared calendars (often end in .ics), or the links of public Google calendars. Anyone with a link can read its calendar."),
        new("clock", "Time format", SettingKind.Choice, "24", [new("24", "24 hours"), new("12", "12 hours")]),
        new("showCountdown", "Show the time until the next event", SettingKind.Toggle, true),
        new("showPassed", "Show passed events", SettingKind.Toggle, true, Hint: "Only where there is space left."),
        new("showUpcoming", "Show the next days", SettingKind.Toggle, true,
            Hint: $"Up to {CalendarView.UpcomingDays} days ahead, only where there is space left."),
        new("strikePassed", "Strike out passed events", SettingKind.Toggle, true),
    ];

    /// <summary>The links that are set. A single one can be saved without a list.</summary>
    public static IReadOnlyList<string> LinksOf(JsonObject own) => [.. AsSaved(own).Where(l => l.Length > 0).Distinct()];

    /// <summary>All links in their places, with empty and repeated ones.</summary>
    internal static IReadOnlyList<string> AsSaved(JsonObject own) =>
        own["link"] is JsonArray list ? [.. list.Select(l => l!.GetValue<string>())] : [own["link"]!.GetValue<string>()];

    public static CalendarOptions OptionsOf(JsonObject own) => new(
        own["clock"]!.GetValue<string>() == "12", own["strikePassed"]!.GetValue<bool>(),
        own["showCountdown"]!.GetValue<bool>(), own["showPassed"]!.GetValue<bool>(),
        own["showUpcoming"]!.GetValue<bool>());
}
