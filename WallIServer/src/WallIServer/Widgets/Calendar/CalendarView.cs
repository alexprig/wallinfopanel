using System.Globalization;
using WallIServer.Scheduling;

namespace WallIServer.Widgets.Calendar;

public enum RowState { Later, Passed, Next }

/// <param name="Time">Empty for an event that takes the whole day.</param>
public sealed record CalendarRow(string Time, string Title, RowState State);

/// <summary>Today's events, ready to be drawn.</summary>
/// <param name="EventCount">All events of today, also those that are not shown.</param>
/// <param name="Countdown">The time until the next event, or null when there is none or it isn't wanted.</param>
/// <param name="NextChange">The next start or end of an event, or midnight.</param>
public sealed record CalendarView(int EventCount, IReadOnlyList<CalendarRow> Rows, string? Countdown, DateTimeOffset NextChange)
{
    private const string NoTitle = "(no title)";

    private sealed record Item(string Title, DateTimeOffset Start, DateTimeOffset End, bool AllDay);

    public static CalendarView Create(CalendarData data, CalendarOptions options, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var today = TimeZoneInfo.ConvertTime(now, timeZone).Date;
        var dayStart = IntervalCalculator.LocalToUtc(today, timeZone);
        var dayEnd = IntervalCalculator.LocalToUtc(today.AddDays(1), timeZone);
        var items = data.Events.Select(e => Today(e, today, dayStart, dayEnd, timeZone)).OfType<Item>()
            .OrderByDescending(i => i.AllDay).ThenBy(i => i.Start).ThenBy(i => i.End)
            .ThenBy(i => i.Title, StringComparer.Ordinal).ToList();

        var next = items.Find(i => !i.AllDay && i.Start > now);
        var rows = items.Select(i => new CalendarRow(
            i.AllDay ? "" : TimeOfDay(i.Start, timeZone, options.TwelveHours),
            i.Title,
            ReferenceEquals(i, next) ? RowState.Next
                : !i.AllDay && i.Start <= now && i.End <= now ? RowState.Passed
                : RowState.Later));
        if (!options.ShowPassed) rows = rows.Where(r => r.State != RowState.Passed);

        var changes = items.Where(i => !i.AllDay).SelectMany(i => new[] { i.Start, i.End }).Where(t => t > now);
        return new CalendarView(items.Count, [.. rows],
            next is not null && options.ShowCountdown ? Until(next.Start - now) : null,
            changes.Append(dayEnd).Min());
    }

    /// <summary>
    /// The rows for a box with space for this many. Passed events go first, the oldest first. Then the latest
    /// ones go, but never the next event; <c>More</c> is their number, and saying so takes one of the rows.
    /// </summary>
    public (IReadOnlyList<CalendarRow> Rows, int More) Fit(int capacity)
    {
        var rows = Rows.ToList();
        while (rows.Count > capacity && rows.FindIndex(r => r.State == RowState.Passed) is >= 0 and var oldest)
            rows.RemoveAt(oldest);
        if (rows.Count <= capacity) return (rows, 0);

        int before = rows.Count, space = Math.Max(1, capacity - 1);
        while (rows.Count > space) rows.RemoveAt(rows.FindLastIndex(r => r.State != RowState.Next));
        return (rows, capacity > 1 ? before - rows.Count : 0);
    }

    /// <summary>The part of an event that is today, or null when there is none.</summary>
    private static Item? Today(CalendarEntry e, DateTime today, DateTimeOffset dayStart, DateTimeOffset dayEnd, TimeZoneInfo timeZone)
    {
        if (e.Clock == CalendarClock.AllDay)
            return e.Start <= today && today < e.End ? new Item(TitleOf(e), dayStart, dayEnd, AllDay: true) : null;

        var (start, end) = e.Clock == CalendarClock.Utc
            ? (new DateTimeOffset(e.Start, TimeSpan.Zero), new DateTimeOffset(e.End, TimeSpan.Zero))
            : (IntervalCalculator.LocalToUtc(e.Start, timeZone), IntervalCalculator.LocalToUtc(e.End, timeZone));
        // An event without a length counts on the day it starts; one that ends at midnight is over.
        if (start >= dayEnd || (end <= dayStart && start < dayStart)) return null;
        return new Item(TitleOf(e), start < dayStart ? dayStart : start, end > dayEnd ? dayEnd : end,
            AllDay: start <= dayStart && end >= dayEnd);
    }

    private static string TitleOf(CalendarEntry e) => WidgetCanvas.Printable(e.Title) is { Length: > 0 } text ? text : NoTitle;

    private static string TimeOfDay(DateTimeOffset time, TimeZoneInfo timeZone, bool twelveHours) =>
        TimeZoneInfo.ConvertTime(time, timeZone).ToString(twelveHours ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Started minutes count: at 7:42:30, an event at 10:00 is in 2:18, as the clock says.</summary>
    private static string Until(TimeSpan time)
    {
        int minutes = (int)Math.Ceiling(time.TotalMinutes);
        return string.Create(CultureInfo.InvariantCulture, $"in {minutes / 60}:{minutes % 60:00}");
    }
}
