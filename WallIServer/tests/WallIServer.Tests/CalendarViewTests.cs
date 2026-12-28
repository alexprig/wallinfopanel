using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Widgets;
using WallIServer.Widgets.Calendar;

namespace WallIServer.Tests;

public class CalendarViewTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly CalendarOptions Default = new();

    /// <summary>A time in Berlin; in November that is an hour ahead of UTC.</summary>
    private static DateTimeOffset At(int day, int hour, int minute = 0, int second = 0) =>
        new(2026, 11, day, hour, minute, second, TimeSpan.FromHours(1));

    private static CalendarEntry Event(string title, DateTimeOffset start, DateTimeOffset end) =>
        new(title, start.UtcDateTime, end.UtcDateTime, CalendarClock.Utc);
    private static CalendarEntry Hour(string title, int hour, int minute = 0) =>
        Event(title, At(21, hour, minute), At(21, hour, minute).AddHours(1));
    private static CalendarEntry Days(string title, int first, int after) =>
        new(title, new(2026, 11, first), new(2026, 11, after), CalendarClock.AllDay);

    private static CalendarView View(DateTimeOffset now, CalendarOptions options, params CalendarEntry[] events) =>
        CalendarView.Create(events, options, now.ToUniversalTime(), Berlin);

    private static readonly CalendarEntry[] Sample = [Hour("Lunch", 12, 30), Hour("Dentist", 10), Hour("Stand-up", 8, 30), Days("Fair", 20, 23)];

    [Fact]
    public void Rows_AreInOrder_WithTheirStates()
    {
        var view = View(At(21, 9, 45), Default, Sample);

        Assert.Equal(4, view.EventCount);
        Assert.Equal([new("", "Fair", RowState.Later), new("08:30", "Stand-up", RowState.Passed),
            new("10:00", "Dentist", RowState.Next), new("12:30", "Lunch", RowState.Later)], view.Rows);
        Assert.Equal("in 0:15", view.Countdown);
        Assert.Equal(At(21, 10), view.NextChange);
    }

    [Fact]
    public void RunningEvent_IsNotNext_AndPassesAtItsEnd()
    {
        var running = View(At(21, 10), Default, Sample);
        Assert.Equal([RowState.Later, RowState.Passed, RowState.Later, RowState.Next], running.Rows.Select(r => r.State));
        Assert.Equal(At(21, 11), running.NextChange);

        Assert.Equal(RowState.Passed, View(At(21, 11), Default, Sample).Rows[2].State);
    }

    [Theory]
    [InlineData(7, 42, 0, "in 2:18")]
    [InlineData(7, 42, 30, "in 2:18")]
    [InlineData(9, 59, 59, "in 0:01")]
    [InlineData(0, 0, 0, "in 10:00")]
    public void Countdown_FollowsTheClock(int hour, int minute, int second, string expected) =>
        Assert.Equal(expected, View(At(21, hour, minute, second), Default, Hour("Dentist", 10)).Countdown);

    [Fact]
    public void Options_AreUsed()
    {
        var view = View(At(21, 9, 45), new(TwelveHours: true, ShowCountdown: false, ShowPassed: false), [.. Sample, Hour("Late", 0, 5)]);
        Assert.Equal(5, view.EventCount); // the hidden ones too
        Assert.Equal(["", "10:00 AM", "12:30 PM"], view.Rows.Select(r => r.Time));
        Assert.Null(view.Countdown);
    }

    [Fact]
    public void SameStart_OnlyOneIsNext() => Assert.Equal([RowState.Next, RowState.Later],
        View(At(21, 9), Default, Hour("B", 10), Hour("A", 10)).Rows.Select(r => r.State));

    [Fact]
    public void OnlyToday_InThePanelsTimeZone()
    {
        var view = View(At(21, 9), Default,
            Event("Ends at midnight", At(20, 22), At(21, 0)),
            Event("From yesterday", At(20, 22), At(21, 2)),
            Event("At midnight", At(21, 0), At(21, 0)),
            Event("Into tomorrow", At(21, 23, 30), At(22, 1)),
            Event("Tomorrow", At(22, 0), At(22, 1)),
            Days("Yesterday", 20, 21), Days("Tomorrow all day", 22, 23));
        Assert.Equal([("00:00", "At midnight"), ("00:00", "From yesterday"), ("23:30", "Into tomorrow")], view.Rows.Select(r => (r.Time, r.Title)));
    }

    [Fact]
    public void EventAroundTheWholeDay_IsAllDay() =>
        Assert.Equal(new CalendarRow("", "Trip", RowState.Later), Assert.Single(View(At(21, 9), Default, Event("Trip", At(18, 10), At(24, 10))).Rows));

    [Fact]
    public void LocalTimes_AreThePanels() =>
        Assert.Equal("07:00", Assert.Single(View(At(21, 5), Default, new CalendarEntry("Alarm", new(2026, 11, 21, 7, 0, 0), new(2026, 11, 21, 7, 0, 0), CalendarClock.Local)).Rows).Time);

    [Fact]
    public void NextChange_IsMidnight_WhenNothingIsLeft()
    {
        Assert.Equal(At(22, 0), View(At(21, 9), Default).NextChange);
        Assert.Equal(At(22, 0), View(At(21, 23), Default, Sample).NextChange);
    }

    [Theory]
    [InlineData("🎂 Birthday  \r\n of Ann 👩‍👩‍👧", "Birthday of Ann")]
    [InlineData("❤️", "(no title)")]
    [InlineData("  ", "(no title)")]
    [InlineData("Käse · Сыр", "Käse · Сыр")]
    public void Titles_AreMadePrintable(string title, string expected) =>
        Assert.Equal(expected, Assert.Single(View(At(21, 9), Default, Hour(title, 10)).Rows).Title);

    [Fact]
    public void NextDays_AreListedOnce_ByDay()
    {
        CalendarEntry[] events =
        [
            Days("Today", 21, 22), Days("Running", 20, 25), Hour("Dinner", 19),
            Event("Late", At(22, 23, 30), At(23, 1)), Days("Paper", 22, 23), Days("Trip", 24, 27), Event("Gym", At(24, 8), At(24, 9)),
            new("Day 14", new(2026, 12, 5), new(2026, 12, 6), CalendarClock.AllDay), new("Day 15", new(2026, 12, 6), new(2026, 12, 7), CalendarClock.AllDay),
        ];

        var view = View(At(21, 9), Default, events);
        Assert.Equal([new("Tomorrow", "Paper"), new("", "23:30 Late"), new("Tue 24 Nov", "Trip"), new("", "08:00 Gym"), new("Sat 5 Dec", "Day 14")], view.Upcoming);
        Assert.Equal(3, view.EventCount);

        Assert.Equal("11:30 PM Late", View(At(21, 9), new(TwelveHours: true), events).Upcoming[1].Title);
        Assert.Empty(View(At(21, 9), new(ShowUpcoming: false), events).Upcoming);
    }

    [Fact]
    public void NextDays_OnlyFillFreeSpace()
    {
        var tomorrow = Days("Paper", 22, 23);
        int full = 21 + 4 * 23; // the header and four rows
        Assert.Equal(Draw(View(At(21, 9), Default, Sample), 252, full), Draw(View(At(21, 9), Default, [.. Sample, tomorrow]), 252, full));
        Assert.NotEqual(Draw(View(At(21, 9), Default, Sample), 252, full + 23), Draw(View(At(21, 9), Default, [.. Sample, tomorrow]), 252, full + 23));
        Assert.NotEqual(Draw(View(At(21, 9), Default)), Draw(View(At(21, 9), Default, tomorrow)));
    }

    /// <summary>P = passed, N = next, others later.</summary>
    [Theory]
    [InlineData("P1 P2 N3 L4 L5", 5, "P1 P2 N3 L4 L5", 0)]
    [InlineData("P1 P2 N3 L4 L5", 4, "P2 N3 L4 L5", 0)]
    [InlineData("P1 P2 N3 L4 L5", 3, "N3 L4 L5", 0)]
    [InlineData("P1 P2 N3 L4 L5", 2, "N3", 2)]
    [InlineData("P1 P2 N3 L4 L5", 1, "N3", 0)]
    [InlineData("L1 L2 L3 N4 L5", 3, "L1 N4", 3)]
    [InlineData("P1 P2 P3", 2, "P2 P3", 0)]
    [InlineData("L1 L2 L3", 1, "L1", 0)]
    public void Fit_KeepsWhatMatters(string all, int capacity, string shown, int more)
    {
        var rows = all.Split(' ').Select(t => new CalendarRow("", t, t[0] switch { 'P' => RowState.Passed, 'N' => RowState.Next, _ => RowState.Later })).ToList();
        var fit = new CalendarView(rows.Count, rows, [], null, default).Fit(capacity);
        Assert.Equal((shown, more), (string.Join(' ', fit.Rows.Select(r => r.Title)), fit.More));
    }

    // ------------------------------------------------------------------ drawing

    private static byte[] Draw(CalendarView view, int w = 264, int h = 248, bool twelveHours = false, bool strike = true) =>
        Gray2.Unpack(BoardRenderer.Render(new Board { Components = [new WidgetComponent { Widget = "calendar", X = 0, Y = 0, W = w, H = h }] },
            new Dictionary<string, Parameter>(), new Dictionary<string, byte[]>(),
            new Dictionary<int, WidgetDrawing> { [0] = (canvas, box) => CalendarDrawing.Draw(canvas, box, view, twelveHours, strike) }));

    [Fact]
    public void OnlyTheCountdownChanges_InBlackAndWhite()
    {
        var first = Draw(View(At(21, 7, 42), Default, Hour("A very long title that needs to be cut somewhere", 10), Hour("Lunch", 12)));
        var later = Draw(View(At(21, 7, 57), Default, Hour("A very long title that needs to be cut somewhere", 10), Hour("Lunch", 12)));

        Assert.NotEqual(first, later);
        Assert.True(Gray2Regions.IsFastEligible(Gray2.Pack(first), Gray2.Pack(later)));
    }

    [Fact]
    public void Everything_IsBlackOrWhite()
    {
        CalendarEntry[] events = [.. Sample, Days("Paper", 22, 23), Hour("Late", 20), Event("Gym", At(24, 8), At(24, 9))];
        foreach (var view in new[] { View(At(21, 9, 45), Default, events), View(At(21, 9), Default), View(At(21, 9), Default, events[^1]) })
            foreach (int h in (int[])[100, 248]) // with "+2 more", and with the next days
                Assert.All(Draw(view, h: h).Distinct(), level => Assert.True(level is Gray2.Black or Gray2.White));
    }

    [Fact]
    public void NextEvent_IsWhiteOnARoundedBlackRectangle()
    {
        var levels = Draw(View(At(21, 9), Default, Hour("X", 10)));
        int Level(int x, int y) => levels[y * Gray2.Width + x];
        int top = Enumerable.Range(0, 248).First(y => Level(132, y) == Gray2.Black && Level(100, y) == Gray2.Black);
        Assert.Equal(Gray2.White, Level(0, top));      // the corner is round
        Assert.Equal(Gray2.Black, Level(0, top + 10));
        Assert.Equal(Gray2.Black, Level(263, top + 10));
    }

    [Fact]
    public void Strike_IsOptional()
    {
        var view = View(At(21, 23), Default, Sample);
        Assert.NotEqual(Draw(view), Draw(view, strike: false));
    }

    [Fact]
    public void AnyBox_CanBeDrawn()
    {
        var views = new[] { View(At(21, 9), Default), View(At(21, 9), Default, Sample), View(At(21, 23), new(ShowPassed: false), Hour("A", 10)), View(At(21, 9), Default, Days("Paper", 22, 23)) };
        using var bitmap = new SKBitmap(Gray2.Width, Gray2.Height);
        using var canvas = new SKCanvas(bitmap);
        foreach (var view in views)
            foreach (int w in (int[])[8, 40, 120, 264, 792])
                foreach (int h in (int[])[8, 24, 60, 272])
                    CalendarDrawing.Draw(canvas, new SKRect(0, 0, w, h), view, twelveHours: true, strikePassed: true); // must not throw
    }
}
