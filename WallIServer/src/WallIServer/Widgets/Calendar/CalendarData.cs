using System.Text.Json.Serialization;
using WallIServer.Boards;

namespace WallIServer.Widgets.Calendar;

/// <summary>What the times of an event mean.</summary>
[JsonConverter(typeof(CamelCaseEnumConverter<CalendarClock>))]
public enum CalendarClock
{
    Utc,
    /// <summary>The same time of day everywhere, so the panel's own time.</summary>
    Local,
    /// <summary>Whole days; the end is the day after the last one.</summary>
    AllDay,
}

/// <summary>One event, or one repeat of it.</summary>
public sealed record CalendarEntry(string Title, DateTime Start, DateTime End, CalendarClock Clock);

/// <summary>The events of a few days around the time they were fetched.</summary>
public sealed record CalendarData(DateTimeOffset FetchedAt, IReadOnlyList<CalendarEntry> Events) : IFetchedData;

/// <summary>Where calendars come from.</summary>
public interface ICalendarSource
{
    /// <exception cref="CalendarException">There is no usable answer.</exception>
    Task<CalendarData> FetchAsync(string link, CancellationToken ct);
}

/// <summary>A calendar can't be fetched or read. The message is shown in the editor and logged, so it never holds the link or the events.</summary>
public sealed class CalendarException(string message) : Exception(message);
