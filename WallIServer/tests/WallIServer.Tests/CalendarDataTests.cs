using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WallIServer.Boards;
using WallIServer.Widgets.Calendar;

namespace WallIServer.Tests;

public class CalendarReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static string Event(string lines, string? uid = null) =>
        $"BEGIN:VEVENT\nUID:{uid ?? Guid.NewGuid().ToString()}\nDTSTAMP:20260101T000000Z\n{lines}\nEND:VEVENT\n";

    private static IReadOnlyList<CalendarEntry> Read(params string[] events) => ReadAt(Now, events);

    private static IReadOnlyList<CalendarEntry> ReadAt(DateTimeOffset now, params string[] events) => CalendarReader.Read(
        ("BEGIN:VCALENDAR\nVERSION:2.0\nPRODID:test\n" + string.Concat(events) + "END:VCALENDAR\n").ReplaceLineEndings("\r\n"), now);

    private static DateTime Utc(int day, int hour, int minute = 0, int month = 11) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);
    private static readonly string Good = Event("SUMMARY:Good\nDTSTART:20261121T150000Z\nDTEND:20261121T160000Z");

    private static void AssertOnlyGood(IReadOnlyList<CalendarEntry> events) => Assert.Equal("Good", Assert.Single(events).Title);

    [Fact]
    public void PlainEvent() => Assert.Equal([new("Good", Utc(21, 15), Utc(21, 16), CalendarClock.Utc)], Read(Good));

    [Fact]
    public void EmptyCalendar_HasNoEvents() => Assert.Empty(Read());

    [Fact]
    public void OnlyTheDaysAroundNow() => AssertOnlyGood(Read(Good,
        Event("SUMMARY:Old\nDTSTART:20261110T100000Z\nDTEND:20261110T110000Z"),
        Event("SUMMARY:Far\nDTSTART:20261220T100000Z\nDTEND:20261220T110000Z")));

    [Fact]
    public void Repeats_KeepTheirLocalTime_OverATimeChange()
    {
        // The clocks in Berlin go back on 25 October.
        var events = ReadAt(new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero),
            Event("SUMMARY:Daily\nDTSTART;TZID=Europe/Berlin:20260701T100000\nDTEND;TZID=Europe/Berlin:20260701T103000\nRRULE:FREQ=DAILY"));
        Assert.Equal(Utc(24, 8, month: 10), Assert.Single(events, e => e.Start.Day == 24).Start);
        Assert.Equal(Utc(25, 9, month: 10), Assert.Single(events, e => e.Start.Day == 25).Start);
    }

    [Fact]
    public void ExceptionDates_AreLeftOut()
    {
        var events = Read(Event("SUMMARY:Daily\nDTSTART:20261101T100000Z\nRRULE:FREQ=DAILY\nEXDATE:20261121T100000Z"));
        Assert.DoesNotContain(events, e => e.Start.Day == 21);
        Assert.Contains(events, e => e.Start.Day == 22);
    }

    [Fact]
    public void ChangedRepeats_ReplaceTheirOriginals()
    {
        var events = Read(
            Event("SUMMARY:Daily\nDTSTART:20261101T100000Z\nDTEND:20261101T110000Z\nRRULE:FREQ=DAILY", "a"),
            Event("SUMMARY:Moved\nRECURRENCE-ID:20261121T100000Z\nDTSTART:20261121T150000Z\nDTEND:20261121T160000Z", "a"),
            Event("SUMMARY:Off\nSTATUS:CANCELLED\nRECURRENCE-ID:20261122T100000Z\nDTSTART:20261122T100000Z\nDTEND:20261122T110000Z", "a"));
        Assert.Equal(new("Moved", Utc(21, 15), Utc(21, 16), CalendarClock.Utc), Assert.Single(events, e => e.Start.Day == 21));
        Assert.DoesNotContain(events, e => e.Start.Day == 22);
    }

    /// <summary>The repeat of 21 November, 10:00 in Berlin, named in other ways than its series does.</summary>
    [Theory]
    [InlineData("RECURRENCE-ID:20261121T090000Z")]
    [InlineData("RECURRENCE-ID;TZID=Europe/London:20261121T090000")]
    [InlineData("RECURRENCE-ID;TZID=W. Europe Standard Time:20261121T100000")]
    [InlineData("RECURRENCE-ID;VALUE=DATE:20261121")]
    public void ChangedRepeat_CanBeNamedInAnotherTimeZone(string id)
    {
        var series = Event("SUMMARY:Daily\nDTSTART;TZID=Europe/Berlin:20261001T100000\nDTEND;TZID=Europe/Berlin:20261001T110000\nRRULE:FREQ=DAILY", "a");
        var moved = Read(series, Event($"SUMMARY:Moved\n{id}\nDTSTART:20261121T150000Z\nDTEND:20261121T160000Z", "a"));
        Assert.Equal("Moved", Assert.Single(moved, e => e.Start.Day == 21).Title);
        var cancelled = Read(series, Event($"SUMMARY:Daily\nSTATUS:CANCELLED\n{id}\nDTSTART:20261121T090000Z\nDTEND:20261121T100000Z", "a"));
        Assert.DoesNotContain(cancelled, e => e.Start.Day == 21);
        Assert.Contains(cancelled, e => e.Start.Day == 22);
    }

    [Fact]
    public void EventRunningForWeeks_IsIncluded() => Assert.Equal([new("Trip", Utc(1, 10), Utc(30, 10), CalendarClock.Utc)],
        Read(Event("SUMMARY:Trip\nDTSTART:20261101T100000Z\nDTEND:20261130T100000Z")));

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20261121\nDTEND;VALUE=DATE:20261123", 23)]
    [InlineData("DTSTART;VALUE=DATE:20261121", 22)]
    [InlineData("DTSTART;VALUE=DATE:20261121\nDTEND;VALUE=DATE:20261121", 22)] // some programs write that for one day
    public void AllDay(string dates, int endDay) => Assert.Equal(
        [new("Fair", new(2026, 11, 21), new(2026, 11, endDay), CalendarClock.AllDay)], Read(Event("SUMMARY:Fair\n" + dates)));

    [Fact]
    public void TimeWithoutZone_IsLocal() => Assert.Equal(
        [new("Alarm", new(2026, 11, 21, 7, 0, 0), new(2026, 11, 21, 7, 30, 0), CalendarClock.Local)],
        Read(Event("SUMMARY:Alarm\nDTSTART:20261121T070000\nDURATION:PT30M")));

    [Fact]
    public void WindowsZoneNames_AreKnown() => Assert.Equal(Utc(21, 9),
        Assert.Single(Read(Event("SUMMARY:W\nDTSTART;TZID=W. Europe Standard Time:20261121T100000"))).Start);

    [Theory]
    [InlineData("Customized Time Zone")]
    [InlineData("\"My: zone\"")]
    public void UnknownZone_IsReadAsLocal(string zone)
    {
        var events = Read(Good, Event($"SUMMARY:C\nDTSTART;TZID={zone}:20261121T100000\nDTEND;TZID={zone}:20261121T110000"));
        Assert.Equal(new("C", new(2026, 11, 21, 10, 0, 0), new(2026, 11, 21, 11, 0, 0), CalendarClock.Local), Assert.Single(events, e => e.Title == "C"));
        Assert.Equal(2, events.Count);
    }

    [Theory]
    [InlineData("DTSTART:20261121T100000Z\nDTEND:20261121T090000Z")]
    [InlineData("LOCATION:no start")]
    [InlineData("DTSTART:20260101T100000Z\nRRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30")] // a day that never comes
    [InlineData("DTSTART:20261301T100000Z")]
    [InlineData("DTSTART:20261121T100000Z\nRRULE:FREQ=FOO")]
    [InlineData("DTSTART:20261121T100000Z\nRRULE:FREQ=DAILY;INTERVAL=0")]
    public void DamagedEvent_DoesNotHideTheOthers(string lines) => AssertOnlyGood(Read(Event("SUMMARY:Bad\n" + lines), Good));

    [Theory(Timeout = 20_000)]
    [InlineData("DTSTART:19700101T000000Z\nRRULE:FREQ=SECONDLY")]
    [InlineData("DTSTART:19700101T000000Z\nRRULE:FREQ=MINUTELY")]
    [InlineData("DTSTART:19700101T000000Z\nRRULE:FREQ=DAILY\nRRULE:FREQ=SECONDLY")]
    [InlineData("DTSTART:00010101T000000Z\nRRULE:FREQ=HOURLY")]
    [InlineData("DTSTART:20200101T000000Z\nRRULE:FREQ=HOURLY;BYMONTH=2;BYMONTHDAY=30")]
    [InlineData("DTSTART:19700101T000000Z\nRRULE:FREQ=HOURLY;BYMINUTE=0,1,2,3,4,5,6,7,8,9;BYSECOND=0,1,2,3,4,5,6,7,8,9")]
    public async Task EndlessRepeats_DoNotHang(string lines) => AssertOnlyGood(await Task.Run(() =>
        Read(Event("SUMMARY:Tick\n" + lines), Good), TestContext.Current.CancellationToken));

    /// <summary>Every second of a year at once, and positions that never exist.</summary>
    [Theory(Timeout = 20_000)]
    [InlineData("YEARLY", 24, 60, "")]
    [InlineData("YEARLY", 24, 60, ";BYSETPOS=-1")]
    [InlineData("YEARLY", 24, 1, ";BYSETPOS=366")]
    [InlineData("MONTHLY", 24, 1, ";BYSETPOS=366")]
    public async Task HugeRules_DoNotHang(string frequency, int hours, int minutes, string more)
    {
        static string To(int count) => string.Join(',', Enumerable.Range(0, count));
        var rule = $"FREQ={frequency};BYMONTHDAY={string.Join(',', Enumerable.Range(1, 31))};BYHOUR={To(hours)};BYMINUTE={To(minutes)};BYSECOND={To(minutes)}{more}";
        var events = await Task.Run(() => Read(Event("SUMMARY:Huge\nDTSTART:20261121T000000Z\nRRULE:" + rule), Good), TestContext.Current.CancellationToken);
        Assert.Contains(events, e => e.Title == "Good");
        Assert.InRange(events.Count, 1, 501);
    }

    [Fact(Timeout = 20_000)]
    public async Task ManyRulesThatNeverMatch_DoNotHang()
    {
        var rules = string.Concat(Enumerable.Repeat("\nRRULE:FREQ=HOURLY;BYMONTH=2;BYMONTHDAY=30", 2000));
        AssertOnlyGood(await Task.Run(() => Read(Event("SUMMARY:Never\nDTSTART:20261121T000000Z" + rules), Good), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void VeryLongRules_AreRefused() => AssertOnlyGood(Read(Good,
        Event("SUMMARY:Long\nDTSTART:20261121T000000Z\nRRULE:FREQ=DAILY;BYMONTHDAY=" + string.Join(',', Enumerable.Repeat("21", 200)))));

    [Fact]
    public void LoneCarriageReturns_AreLineBreaksToo()
    {
        var rule = "RRULE:FREQ=DAILY;BYMONTHDAY=" + string.Join(',', Enumerable.Repeat("21", 200));
        Assert.Empty(CalendarReader.Read("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nDTSTART:20261121T000000Z\r\n"
            + $"SUMMARY:x\r{rule}\r\nEND:VEVENT\r\nEND:VCALENDAR", Now)); // the long rule is seen, and refused
    }

    [Theory]
    [InlineData("20200221T120000Z", "FREQ=HOURLY;BYMONTH=11;BYMONTHDAY=21;BYHOUR=12")] // long searches that do end
    [InlineData("20001121T120000Z", "FREQ=DAILY;BYMONTH=11;BYMONTHDAY=21")]
    public void RareRepeats_AreStillFound(string start, string rule) =>
        Assert.Equal(Utc(21, 12), Assert.Single(Read(Event($"SUMMARY:Rare\nDTSTART:{start}\nRRULE:{rule}"))).Start);

    [Fact]
    public void TooMuchWork_IsRefused_SoTheLastCopyStays() => Assert.Throws<CalendarException>(() => CalendarReader.Read(
        "BEGIN:VCALENDAR\r\n" + Good.ReplaceLineEndings("\r\n") + "END:VCALENDAR", Now, maxTime: TimeSpan.Zero));

    [Fact]
    public void OldRepeats_AreStillShown()
    {
        Assert.Equal(19, Read(Event("SUMMARY:Daily\nDTSTART:19700101T100000Z\nRRULE:FREQ=DAILY")).Count);
        Assert.Equal(19 * 24, Read(Event("SUMMARY:Hourly\nDTSTART:20200101T000000Z\nRRULE:FREQ=HOURLY")).Count);
        Assert.Single(Read(Event("SUMMARY:Birthday\nDTSTART;VALUE=DATE:19001121\nRRULE:FREQ=YEARLY")));
    }

    [Fact]
    public void HugeTitles_AreCut()
    {
        var title = Assert.Single(Read(Event("SUMMARY:" + new string('a', 199) + "🎂" + new string('b', 100_000) + "\nDTSTART:20261121T150000Z"))).Title;
        Assert.Equal(new string('a', 199), title); // not half an emoji
    }

    [Fact]
    public void DamageInWhatIsNotShown_DoesNotMatter() => Assert.Equal(["Good", "Ok"], Read(Good, Event("""
        SUMMARY:Ok
        DTSTART:20261121T170000Z
        CREATED:00001231T000000Z
        DESCRIPTION:first line
        second line, not folded
        BEGIN:VALARM
        SUMMARY:Alarm
        TRIGGER:nonsense
        DURATION:PT99H
        END:VALARM
        """)).Select(e => e.Title));

    [Fact]
    public void LongTitles_AreUnfolded() => Assert.Equal("A long title, with a comma",
        Assert.Single(Read(Event("SUMMARY:A long ti\n tle\\, with a comma\nDTSTART:20261121T150000Z"))).Title);

    [Theory]
    [InlineData("")]
    [InlineData("<!doctype html><title>Sign in</title>")]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nsecret text")]
    public void AnythingElse_IsRefused_WithoutQuotingIt(string text) =>
        Assert.DoesNotContain("secret", Assert.Throws<CalendarException>(() => CalendarReader.Read(text, Now)).ToString());
}

public class CalendarFetchTests : IDisposable
{
    private const string Link = "https://calendar.test/private-SECRET/basic.ics";

    private const string GoogleAddress = "https://calendar.google.com/calendar/ical/abc%40group.calendar.google.com/public/basic.ics";

    /// <summary>Collects everything the app logs.</summary>
    private sealed class FullLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception) + exception);
        public void Dispose() { }
    }

    private sealed class FakeWeb : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Answer { get; set; } = () => new(HttpStatusCode.OK)
        {
            Content = new StringContent("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n"),
        };
        public Uri? Asked { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri;
            return Task.FromResult(Answer());
        }
    }

    private readonly FakeWeb _web = new();
    private readonly FullLog _log = new();
    private readonly TestApp _app;

    public CalendarFetchTests() => _app = new TestApp
    {
        ConfigureServices = services =>
        {
            services.AddSingleton<ILoggerProvider>(_log);
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace));
            services.AddHttpClient(CalendarClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _web);
        },
    };

    public void Dispose() => _app.Dispose();

    private CalendarClient Client => ActivatorUtilities.CreateInstance<CalendarClient>(_app.Services);
    private CalendarCache Cache => _app.Services.GetRequiredService<CalendarCache>();
    private CalendarRefresher Refresher() => ActivatorUtilities.CreateInstance<CalendarRefresher>(_app.Services);

    [Theory]
    [InlineData("webcal://calendar.test/a.ics", "https://calendar.test/a.ics")]
    [InlineData("WEBCAL://calendar.test/a.ics", "https://calendar.test/a.ics")]
    [InlineData("http://calendar.test/a.ics", "http://calendar.test/a.ics")]
    // "abc@group.calendar.google.com" in Base64, plain, and in the address of a page to embed
    [InlineData("https://calendar.google.com/calendar/u/0?cid=YWJjQGdyb3VwLmNhbGVuZGFyLmdvb2dsZS5jb20", GoogleAddress)]
    [InlineData("https://calendar.google.com/calendar/u/0/r?cid=YWJjQGdyb3VwLmNhbGVuZGFyLmdvb2dsZS5jb20=", GoogleAddress)]
    [InlineData("https://calendar.google.com/calendar/render?cid=abc%40group.calendar.google.com", GoogleAddress)]
    [InlineData("https://calendar.google.com/calendar/embed?src=abc%40group.calendar.google.com&ctz=Europe%2FWarsaw", GoogleAddress)]
    [InlineData(GoogleAddress, GoogleAddress)]
    [InlineData("https://calendar.google.com/calendar/u/0?cid=***", "https://calendar.google.com/calendar/u/0?cid=***")]
    [InlineData("https://calendar.test/?cid=YWJjQGdyb3VwLmNhbGVuZGFyLmdvb2dsZS5jb20", "https://calendar.test/?cid=YWJjQGdyb3VwLmNhbGVuZGFyLmdvb2dsZS5jb20")]
    public async Task Fetches_TheAddress(string link, string address)
    {
        var data = await Client.FetchAsync(link, default);
        Assert.Equal(address, _web.Asked!.AbsoluteUri);
        Assert.Equal(_app.Time.Now, data.FetchedAt);
        Assert.Empty(data.Events);
    }

    [Fact]
    public async Task ReadsUtf8_WithoutBeingTold()
    {
        _web.Answer = () => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(
                "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nSUMMARY:Käse · Сыр\r\nDTSTART:20261121T150000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")).ToArray()),
        };
        Assert.Equal("Käse · Сыр", Assert.Single((await Client.FetchAsync(Link, default)).Events).Title);
    }

    [Theory]
    [InlineData("https://calendar.google.com/calendar/u/0?cid=YWJjQGdtYWlsLmNvbQ", 404, "secret address in iCal format")]
    [InlineData(Link, 404, "no calendar at this address")]
    [InlineData(Link, 403, "isn't shared")]
    [InlineData(Link, 500, "HTTP 500")]
    [InlineData(Link, 200, "web page")]
    public async Task Failures_AreExplained(string link, int status, string reason)
    {
        _web.Answer = () => new((HttpStatusCode)status) { Content = new StringContent("<html>") };
        var failure = await Assert.ThrowsAsync<CalendarException>(() => Client.FetchAsync(link, default));
        Assert.Contains(reason, failure.Message);
    }

    [Fact]
    public async Task TooMuchData_IsRefused()
    {
        _web.Answer = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[CalendarClient.MaxBytes + 1]) };
        Assert.Contains("10 MB", (await Assert.ThrowsAsync<CalendarException>(() => Client.FetchAsync(Link, default))).Message);
    }

    [Fact]
    public async Task TheLink_IsNeverLogged()
    {
        _app.CreateClient().Dispose(); // starts the app
        var cache = ActivatorUtilities.CreateInstance<CalendarCache>(_app.Services, Client);
        await cache.RefreshAsync(Link, TimeSpan.Zero, default);
        _app.Time.Now += TimeSpan.FromHours(1);
        _web.Answer = () => new(HttpStatusCode.NotFound);
        await cache.RefreshAsync(Link, TimeSpan.Zero, default);
        _app.Time.Now += TimeSpan.FromHours(1);
        _web.Answer = () => throw new InvalidOperationException("can't open " + Link);
        await cache.RefreshAsync(Link, TimeSpan.Zero, default);

        Assert.Contains(_log.Lines, l => l.Contains("HTTP 404"));
        Assert.DoesNotContain(_log.Lines, l => l.Contains("SECRET"));
    }

    [Fact]
    public async Task File_IsNamedByAHash_AndSurvivesRestart()
    {
        CalendarEntry[] events =
        [
            new("Utc", new(2026, 11, 21, 9, 0, 0, DateTimeKind.Utc), new(2026, 11, 21, 10, 0, 0, DateTimeKind.Utc), CalendarClock.Utc),
            new("Local", new(2026, 11, 21, 9, 0, 0), new(2026, 11, 21, 10, 0, 0), CalendarClock.Local),
            new("Day", new(2026, 11, 21), new(2026, 11, 22), CalendarClock.AllDay),
        ];
        _app.Calendar.Events = events;
        await Cache.RefreshAsync(Link, TimeSpan.Zero, default);

        var file = Assert.Single(Directory.GetFiles(Path.Combine(_app.DataDir, "widgets", "calendar")));
        Assert.Matches("^[0-9a-f]{16}\\.json$", Path.GetFileName(file));
        Assert.DoesNotContain("SECRET", await File.ReadAllTextAsync(file));
        var again = await ActivatorUtilities.CreateInstance<CalendarCache>(_app.Services).ReadAsync(Link, default);
        Assert.Equal(events, again!.Events);
        Assert.Equal(events.Select(e => e.Start.Kind), again.Events.Select(e => e.Start.Kind));
    }

    [Fact]
    public async Task Refresher_FetchesEachLinkOnce_Every15Minutes()
    {
        static WidgetComponent Copy(string link) => new() { Widget = "calendar", W = 264, H = 248, Settings = new JsonObject { ["link"] = link } };
        await _app.CreateDeviceAsync("hall");
        await _app.CreateDeviceAsync("desk");
        await _app.SetBoardAsync("hall", Copy(Link), new WidgetComponent { Widget = "calendar", W = 264, H = 248, Settings = new JsonObject { ["link"] = new JsonArray(Link, "https://calendar.test/b.ics") } });
        await _app.SetBoardAsync("desk", Copy(Link));

        await Refresher().RunOnceAsync(default);
        Assert.Equal(["https://calendar.test/b.ics", Link], _app.Calendar.Fetched.Order());

        _app.Time.Now += TimeSpan.FromMinutes(14);
        await Refresher().RunOnceAsync(default);
        Assert.Equal(2, _app.Calendar.Fetched.Count);
        _app.Time.Now += TimeSpan.FromMinutes(1);
        await Refresher().RunOnceAsync(default);
        Assert.Equal(4, _app.Calendar.Fetched.Count);
    }
}
