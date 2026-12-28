using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.DataTypes;
using ICalendar = Ical.Net.Calendar;
using ICalendarEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace WallIServer.Widgets.Calendar;

/// <summary>Turns an iCal file into the events of a few days, with all repeats worked out.</summary>
internal static partial class CalendarReader
{
    // Data is shown for up to a day, and "today" can start or end up to 14 hours away from UTC.
    private const int DaysBefore = 2, DaysAfter = 4;

    /// <exception cref="CalendarException">It is not an iCal file.</exception>
    public static IReadOnlyList<CalendarEntry> Read(string ics, DateTimeOffset now)
    {
        if (!ics.AsSpan().TrimStart().StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new CalendarException("The answer is not an iCal calendar.");
        CalendarCollection calendars;
        try { calendars = CalendarCollection.Load(WithKnownTimeZones(ics)); }
        catch (Exception ex) { throw new CalendarException($"The calendar can't be read ({ex.GetType().Name})."); }

        var from = now.UtcDateTime.Date.AddDays(-DaysBefore);
        var to = now.UtcDateTime.Date.AddDays(DaysAfter);
        var result = new List<CalendarEntry>();
        // Each event with its changed repeats on its own, so that a damaged one doesn't take the others with it.
        foreach (var group in calendars.SelectMany(c => c.Events).GroupBy(e => e.Uid))
        {
            if (group.Any(RepeatsTooOften)) continue;
            try { result.AddRange(Entries(group, from, to)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // the library throws many kinds
        }
        return result;
    }

    private static List<CalendarEntry> Entries(IEnumerable<ICalendarEvent> events, DateTime from, DateTime to)
    {
        var calendar = new ICalendar();
        calendar.Events.AddRange(events);
        var result = new List<CalendarEntry>();
        // In order of their start, and including those that are still running at the first day.
        foreach (var occurrence in calendar.GetOccurrences<ICalendarEvent>(new CalDateTime(from, "UTC"), null))
        {
            var start = occurrence.Period.StartTime;
            if (start.Value >= to) break;
            var source = (ICalendarEvent)occurrence.Source;
            if (string.Equals(source.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(Entry(source.Summary ?? "", start, occurrence.Period.EffectiveEndTime ?? start));
        }
        return result;
    }

    private static CalendarEntry Entry(string title, CalDateTime start, CalDateTime end)
    {
        if (!start.HasTime)
        {
            var first = Unspecified(start.Value.Date);
            var after = Unspecified(end.Value.Date);
            return new(title, first, after > first ? after : first.AddDays(1), CalendarClock.AllDay);
        }
        return start.IsFloating
            ? new(title, Unspecified(start.Value), Unspecified(end.Value), CalendarClock.Local)
            : new(title, start.AsUtc, end.AsUtc, CalendarClock.Utc);
    }

    private static DateTime Unspecified(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Unspecified);

    /// <summary>Counting the seconds or minutes since the first repeat could take forever.</summary>
    private static bool RepeatsTooOften(ICalendarEvent e) =>
        e.RecurrenceRule?.Frequency is FrequencyType.Secondly or FrequencyType.Minutely;

    [GeneratedRegex(@"\r?\n[ \t]")]
    private static partial Regex FoldedLine();

    [GeneratedRegex(@";TZID=(?:""(?<id>[^""\r\n]*)""|(?<id>[^"":;\r\n]*))", RegexOptions.IgnoreCase)]
    private static partial Regex TimeZoneId();

    /// <summary>
    /// Some programs name their own time zones ("Customized Time Zone"), which the library refuses. Such times
    /// become local ones.
    /// </summary>
    private static string WithKnownTimeZones(string ics)
    {
        var known = new Dictionary<string, bool>();
        return TimeZoneId().Replace(FoldedLine().Replace(ics, ""), match =>
        {
            var id = match.Groups["id"].Value;
            if (!known.TryGetValue(id, out var isKnown)) known[id] = isKnown = IsKnown(id);
            return isKnown ? match.Value : "";
        });
    }

    private static bool IsKnown(string timeZone)
    {
        try
        {
            _ = new CalDateTime(new DateTime(2026, 1, 1), timeZone).AsUtc;
            return true;
        }
        catch (ArgumentException) { return false; }
    }
}
