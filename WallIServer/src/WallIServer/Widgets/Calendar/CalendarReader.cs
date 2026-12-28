using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using ICalendar = Ical.Net.Calendar;
using ICalendarEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace WallIServer.Widgets.Calendar;

/// <summary>Turns an iCal file into the events of a few days, with all repeats worked out.</summary>
internal static partial class CalendarReader
{
    // Data is shown for up to a day, and "today" can start or end up to 14 hours away from UTC.
    private const int DaysBefore = 2, DaysAfter = CalendarView.UpcomingDays + 3;

    // Events can come from strangers, so what one of them can cost is limited.
    private const int MaxTitleLength = 200, MaxEntriesPerEvent = 500, MaxEntries = 5000;
    /// <summary>Repeats to count from the first one until today: hourly for some 50 years.</summary>
    private const double MaxRepeats = 500_000;
    private const double MaxPerDay = 24;
    /// <summary>Steps without a match after which the library gives up on a rule: hourly for more than a year.</summary>
    private const int MaxSearch = 10_000;
    /// <summary>What that search counts for each rule, as repeats: some steps are slow.</summary>
    private const double SearchCost = 50_000;
    /// <summary>Usual rules have less than 100 characters; endless lists in them take long to follow.</summary>
    private const int MaxRuleLength = 500;
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(20);
    private static readonly EvaluationOptions Limits = new() { MaxUnmatchedIncrementsLimit = MaxSearch };

    /// <exception cref="CalendarException">It is not an iCal file, or working out its repeats takes too long.</exception>
    public static IReadOnlyList<CalendarEntry> Read(string ics, DateTimeOffset now, TimeSpan? maxTime = null)
    {
        var started = Stopwatch.GetTimestamp();
        if (!ics.AsSpan().TrimStart().StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)
            || !ics.AsSpan().TrimEnd().EndsWith("END:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new CalendarException("This is not a calendar, but perhaps a web page. Use the calendar's iCal address.");
        var events = Load(EventTexts(ics));

        var from = now.UtcDateTime.Date.AddDays(-DaysBefore);
        var to = now.UtcDateTime.Date.AddDays(DaysAfter);
        var result = new List<CalendarEntry>();
        // Each event with its changed repeats on its own, so that a damaged one doesn't take the others with it.
        foreach (var group in events.GroupBy(e => e.Uid))
        {
            if (result.Count >= MaxEntries) break;
            if (Stopwatch.GetElapsedTime(started) > (maxTime ?? MaxTime)) throw new CalendarException("The calendar takes too long to read.");
            if (group.Sum(e => Repeats(e, to)) > MaxRepeats) continue;
            try { result.AddRange(Entries([.. group], from, to)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { } // the library throws many kinds
        }
        return result;
    }

    /// <summary>
    /// The events, each as text with only the lines that matter here. Damage elsewhere, such as in a description
    /// or an alarm, then does no harm.
    /// </summary>
    private static List<string> EventTexts(string ics)
    {
        var result = new List<string>();
        var known = new Dictionary<string, bool>();
        StringBuilder? text = null;  // of the event that is being read
        int inner = 0;               // depth inside it, e.g. in an alarm
        bool refused = false;
        // The library also takes a lone \r as a line break, so nothing may hide behind one.
        var lines = FoldedLine().Replace(ics.Replace("\r\n", "\n").Replace('\r', '\n'), "").Split('\n');
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd(' ');
            int end = line.AsSpan().IndexOfAny(':', ';');
            if (end < 0) continue;
            var name = line[..end].ToUpperInvariant();
            if (text is null)
            {
                if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)) (text, inner, refused) = (new(), 0, false);
            }
            else if (name == "BEGIN") inner++;
            else if (name == "END" && inner > 0) inner--;
            else if (name == "END")
            {
                if (!refused) result.Add($"BEGIN:VEVENT\r\n{text}END:VEVENT\r\n");
                text = null;
            }
            else if (inner == 0 && name is "UID" or "SUMMARY" or "STATUS" or "DTSTART" or "DTEND" or "DURATION"
                or "RRULE" or "RDATE" or "EXDATE" or "RECURRENCE-ID" or "SEQUENCE")
            {
                refused |= name == "RRULE" && line.Length > MaxRuleLength;
                text.Append(name == "SUMMARY" ? line : WithKnownTimeZone(line, known)).Append("\r\n");
            }
        }
        return result;
    }

    /// <summary>All at once, which is fast; only when that fails one by one, without the damaged ones.</summary>
    private static List<ICalendarEvent> Load(List<string> events)
    {
        static IEnumerable<ICalendarEvent> Parse(string events) =>
            CalendarCollection.Load($"BEGIN:VCALENDAR\r\nVERSION:2.0\r\n{events}END:VCALENDAR\r\n").SelectMany(c => c.Events);

        try { return [.. Parse(string.Concat(events))]; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { } // the library throws many kinds
        var result = new List<ICalendarEvent>();
        foreach (var text in events)
        {
            try { result.AddRange(Parse(text)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        return result;
    }

    private static List<CalendarEntry> Entries(IReadOnlyCollection<ICalendarEvent> events, DateTime from, DateTime to)
    {
        var series = events.FirstOrDefault(e => e.RecurrenceIdentifier is null);
        foreach (var changed in events)
            if (changed.RecurrenceIdentifier is { } id && series?.DtStart is { } first)
                changed.RecurrenceIdentifier = new RecurrenceIdentifier(NamedLike(first, id.StartTime), id.Range);

        var calendar = new ICalendar();
        calendar.Events.AddRange(events);
        var result = new List<CalendarEntry>();
        // In order of their start, and including those that are still running at the first day.
        foreach (var occurrence in calendar.GetOccurrences<ICalendarEvent>(new CalDateTime(from, "UTC"), Limits))
        {
            var start = occurrence.Period.StartTime;
            if (start.Value >= to || result.Count >= MaxEntriesPerEvent) break;
            var source = (ICalendarEvent)occurrence.Source;
            if (string.Equals(source.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(Entry(Title(source), start, occurrence.Period.EffectiveEndTime ?? start));
        }
        return result;
    }

    /// <summary>
    /// The start of a repeat, in the time zone of its series: the library finds the repeat that it replaces
    /// only then.
    /// </summary>
    private static CalDateTime NamedLike(CalDateTime first, CalDateTime repeat)
    {
        if (!first.HasTime) return new CalDateTime(DateOnly.FromDateTime(repeat.Value));
        if (!repeat.HasTime) return new CalDateTime(repeat.Value.Date + first.Value.TimeOfDay, first.TzId, true);
        return first.IsFloating || repeat.IsFloating ? repeat : repeat.ToTimeZone(first.TzId!);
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

    private static string Title(ICalendarEvent e)
    {
        var title = e.Summary ?? "";
        if (title.Length <= MaxTitleLength) return title;
        return title[..(char.IsHighSurrogate(title[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength)];
    }

    /// <summary>About how many repeats the library has to count, from the first one on. That could take forever.</summary>
#pragma warning disable CS0618 // obsolete, but the library still reads and follows several rules
    private static double Repeats(ICalendarEvent e, DateTime to) => e.RecurrenceRules.Sum(rule =>
#pragma warning restore CS0618
    {
        if (rule.Frequency is FrequencyType.Secondly or FrequencyType.Minutely) return double.PositiveInfinity;
        double days = e.DtStart is { } start ? Math.Max(1, (to - start.Value).TotalDays) : 1;
        double perDay = (rule.Frequency == FrequencyType.Hourly ? 24.0 : Math.Max(1, rule.ByHour.Count))
            * Math.Max(1, rule.ByMinute.Count) * Math.Max(1, rule.BySecond.Count);
        if (perDay > MaxPerDay) return double.PositiveInfinity; // a rule can list all seconds of a year for one step
        return days * perDay + SearchCost;
    });

    [GeneratedRegex(@"\n[ \t]")]
    private static partial Regex FoldedLine();

    [GeneratedRegex(@";TZID=(?:""(?<id>[^""\r\n]*)""|(?<id>[^"":;\r\n]*))", RegexOptions.IgnoreCase)]
    private static partial Regex TimeZoneId();

    /// <summary>
    /// Some programs name their own time zones ("Customized Time Zone"), which the library refuses. Such times
    /// become local ones.
    /// </summary>
    private static string WithKnownTimeZone(string line, Dictionary<string, bool> known) => TimeZoneId().Replace(line, match =>
    {
        var id = match.Groups["id"].Value;
        if (!known.TryGetValue(id, out var isKnown)) known[id] = isKnown = IsKnown(id);
        return isKnown ? match.Value : "";
    });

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
