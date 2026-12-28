using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Widgets;
using WallIServer.Widgets.Calendar;

namespace WallIServer.Tests;

/// <summary>The calendar widget through the API. It is 12:00 UTC on 21 November.</summary>
public class CalendarWidgetTests : IDisposable
{
    private const string Link = "https://calendar.test/a.ics";
    private readonly TestApp _app = new();
    private readonly HttpClient _admin;
    private string? _token;

    public CalendarWidgetTests()
    {
        _admin = _app.Admin();
        _app.Calendar.Events = [Event("Dentist", 14, 18), Event("Dinner", 19, 0)];
    }

    public void Dispose() { _admin.Dispose(); _app.Dispose(); }

    private static CalendarEntry Event(string title, int hour, int minute)
    {
        var start = new DateTime(2026, 11, 21, hour, minute, 0, DateTimeKind.Utc);
        return new(title, start, start.AddHours(1), CalendarClock.Utc);
    }

    private static WidgetComponent Calendar(string? link = Link) => new()
    {
        Widget = "calendar", X = 8, Y = 8, W = 264, H = 248, Settings = link is null ? [] : new JsonObject { ["link"] = link },
    };

    private static byte[] Drawn(WidgetDrawing drawing) => BoardRenderer.Render(new Board { Components = [Calendar()] },
        new Dictionary<string, Parameter>(), new Dictionary<string, byte[]>(), new Dictionary<int, WidgetDrawing> { [0] = drawing });

    private static byte[] Message(string message) => Drawn((canvas, box) => WidgetCanvas.Message(canvas, box, message, sharp: true));

    private byte[] Shown(IReadOnlyList<CalendarEntry>? events = null, int missing = 0)
    {
        var view = CalendarView.Create(events ?? _app.Calendar.Events, new(), _app.Time.Now, TimeZoneInfo.Utc);
        return Drawn((canvas, box) => CalendarDrawing.Draw(canvas, box, view, twelveHours: false, strikePassed: true, missing));
    }

    private async Task<HttpResponseMessage> PollAsync(string? etag = null, params BoardComponent[] components)
    {
        _token ??= await _app.CreateDeviceAsync("hall", new { intervalSeconds = 900 });
        if (components.Length > 0) await _app.SetBoardAsync("hall", components);
        using var device = _app.Device(_token);
        if (etag is not null) device.DefaultRequestHeaders.TryAddWithoutValidation("If-None-Match", etag);
        return await device.GetAsync("/api/panel/hall");
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, WidgetComponent component) =>
        _admin.SendAsync(new(method, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(new Board { Components = [component] }, Board.JsonOptions), Encoding.UTF8, "application/json"),
        });

    private async Task<byte[]> PreviewAsync(WidgetComponent component)
    {
        _token ??= await _app.CreateDeviceAsync("hall", new { intervalSeconds = 900 });
        var res = await SendAsync(HttpMethod.Post, "/api/devices/hall/board/preview", component);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsByteArrayAsync();
    }

    private static string? NextInterval(HttpResponseMessage res) => res.Headers.TryGetValues("X-Next-Interval", out var v) ? v.Single() : null;

    [Fact]
    public async Task Calendar_IsListed()
    {
        var w = Assert.Single((await _admin.GetFromJsonAsync<JsonElement>("/api/widgets")).EnumerateArray(),
            w => w.GetProperty("type").GetString() == "calendar");
        Assert.Empty(w.GetProperty("sharedSettings").EnumerateArray());
        Assert.Equal(["link", "clock", "showCountdown", "showPassed", "showUpcoming", "strikePassed"],
            w.GetProperty("ownSettings").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Preview_FetchesTheCalendar_OnceForAllItsViews()
    {
        Assert.Equal(PngPreview.Render(Message("Choose a calendar")), await PreviewAsync(Calendar(null)));
        Assert.Empty(_app.Calendar.Fetched);

        Assert.Equal(PngPreview.Render(Shown()), await PreviewAsync(Calendar()));
        await PreviewAsync(Calendar());
        Assert.Equal([Link], _app.Calendar.Fetched);
    }

    [Fact]
    public async Task Panel_NeverFetches()
    {
        var res = await PollAsync(null, Calendar());
        Assert.Equal(Message("No data"), await res.Content.ReadAsByteArrayAsync());
        Assert.Empty(_app.Calendar.Fetched);
        Assert.Null(NextInterval(res));
    }

    [Fact]
    public async Task Outage_ShowsTheLastEvents_ForADay()
    {
        await PreviewAsync(Calendar());
        _app.Calendar.Failure = new CalendarException("down");
        _app.Time.Now += TimeSpan.FromHours(11);
        Assert.Equal(Shown(), await (await PollAsync(null, Calendar())).Content.ReadAsByteArrayAsync());

        _app.Time.Now += TimeSpan.FromHours(14);
        Assert.Equal(Message("No data"), await (await PollAsync()).Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Panel_WakesAfterAnEventStarts_AndAfterMidnight()
    {
        await PreviewAsync(Calendar());
        Assert.Null(NextInterval(await PollAsync(null, Calendar())));

        _app.Time.Now += TimeSpan.FromMinutes(128); // 14:08, the dentist is at 14:18
        Assert.Equal("660", NextInterval(await PollAsync()));

        _app.Time.Now += TimeSpan.FromMinutes(582); // 23:50
        Assert.Equal("660", NextInterval(await PollAsync()));
    }

    [Fact]
    public async Task ANewCountdown_UsesTheFastRefresh()
    {
        await PreviewAsync(Calendar());
        var etag = (await PollAsync(null, Calendar())).Headers.ETag!.Tag;
        _app.Time.Now += TimeSpan.FromMinutes(15);

        var res = await PollAsync(etag);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("fast", res.Headers.GetValues("X-Refresh").Single());
    }

    [Fact]
    public async Task APassedEvent_UsesTheFastRefresh()
    {
        await PreviewAsync(Calendar());
        _app.Time.Now += TimeSpan.FromMinutes(180); // 15:00, the dentist takes until 15:18
        var etag = (await PollAsync(null, Calendar())).Headers.ETag!.Tag;
        _app.Time.Now += TimeSpan.FromMinutes(20);

        var res = await PollAsync(etag);

        Assert.Equal("fast", res.Headers.GetValues("X-Refresh").Single());
        Assert.True(res.Headers.Contains("X-Regions"));
    }

    [Fact]
    public async Task Board_WithABadLink_IsNotSaved()
    {
        await _app.CreateDeviceAsync("hall");
        var res = await SendAsync(HttpMethod.Put, "/api/devices/hall/board", Calendar("calendar.test"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("components[0].settings.link", await res.Content.ReadAsStringAsync());
    }

    private static WidgetComponent Calendars(params string[] links) =>
        Calendar() with { Settings = new JsonObject { ["link"] = new JsonArray([.. links.Select(l => (JsonNode)l)]) } };

    [Fact]
    public async Task SeveralCalendars_AreMerged_AndCommonEventsShownOnce()
    {
        const string other = "https://calendar.test/b.ics";
        CalendarEntry[] mine = [Event("Dentist", 14, 18), Event("Dinner", 19, 0)], theirs = [Event("Gym", 16, 0), Event("Dinner", 19, 0)];
        _app.Calendar.ByLink = new() { [Link] = mine, [other] = theirs };

        Assert.Equal(PngPreview.Render(Shown([.. mine, theirs[0]])), await PreviewAsync(Calendars(Link, "", other, Link)));
        Assert.Equal([Link, other], _app.Calendar.Fetched.Order());
    }

    [Fact]
    public async Task AMissingCalendar_IsMentioned_AndTheOthersAreShown()
    {
        await PreviewAsync(Calendar());
        Assert.Equal(Shown(missing: 1), await (await PollAsync(null, Calendars(Link, "https://calendar.test/b.ics"))).Content.ReadAsByteArrayAsync());
        Assert.NotEqual(Shown(), Shown(missing: 1));
    }

    private async Task<JsonElement> ProblemsAsync(string settings, HttpStatusCode status = HttpStatusCode.OK, string type = "calendar")
    {
        var res = await _admin.PostAsync($"/api/widgets/{type}/problems", new StringContent(settings, Encoding.UTF8, "application/json"));
        Assert.Equal(status, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Problems_NameTheLinkAndTheReason()
    {
        await PreviewAsync(Calendar());
        _app.Calendar.Failure = new CalendarException("It is private.");

        var problem = Assert.Single((await ProblemsAsync($$"""{"link":["{{Link}}","","https://calendar.test/b.ics"]}""")).EnumerateArray());

        Assert.Equal(("link", 2, "It is private."), (problem.GetProperty("setting").GetString(), problem.GetProperty("index").GetInt32(), problem.GetProperty("message").GetString()));
    }

    [Fact]
    public async Task Problems_EndWhenTheCalendarLoads()
    {
        _app.Calendar.Failure = new CalendarException("down");
        Assert.Single((await ProblemsAsync($$"""{"link":"{{Link}}"}""")).EnumerateArray());
        _app.Calendar.Failure = null;
        _app.Time.Now += TimeSpan.FromMinutes(3);
        Assert.Empty((await ProblemsAsync($$"""{"link":"{{Link}}"}""")).EnumerateArray());
    }

    [Fact]
    public async Task Problems_OfOtherRequests()
    {
        Assert.Empty((await ProblemsAsync("{}")).EnumerateArray());
        Assert.Empty((await ProblemsAsync("{}", type: "weather")).EnumerateArray());
        await ProblemsAsync("""{"link":"nonsense"}""", HttpStatusCode.BadRequest);
        await ProblemsAsync("[]", HttpStatusCode.BadRequest);
        await ProblemsAsync("{}", HttpStatusCode.NotFound, "nothing");
    }
}
