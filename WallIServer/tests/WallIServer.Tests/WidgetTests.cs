using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Widgets;

namespace WallIServer.Tests;

/// <summary>Fills its box dark grey and records what it was asked for.</summary>
public sealed class FakeWidget : IWidget
{
    public string Type => "fake";
    public string Name => "Fake";
    public int DefaultWidth => 120;
    public int DefaultHeight => 60;
    public string? Credit => "Fake data";
    public string? CreditUrl => "https://example.test/";

    public IReadOnlyList<WidgetSetting> SharedSettings { get; } =
    [
        new("unit", "Unit", SettingKind.Choice, "c", [new("c", "Celsius"), new("f", "Fahrenheit")]),
        new("parts", "Parts", SettingKind.Flags, new JsonArray("now", "later"), [new("now", "Now"), new("later", "Later")]),
        new("place", "Place", SettingKind.Place, null, Hint: "A city"),
    ];

    public IReadOnlyList<WidgetSetting> OwnSettings { get; } =
        [new("mode", "Mode", SettingKind.Choice, "a", [new("a", "A"), new("b", "B")])];

    public bool ThrowInPrepare { get; set; }
    public bool ThrowInDrawing { get; set; }
    /// <summary>Draws the left half only, so the rest of the box shows what is around the drawing.</summary>
    public bool LeftHalfOnly { get; set; }
    public WidgetContext? Last { get; private set; }

    /// <summary>When it says that it changes next.</summary>
    public DateTimeOffset? NextChange { get; set; }

    public Task<PreparedWidget> PrepareAsync(WidgetContext context, CancellationToken ct)
    {
        Last = context;
        if (ThrowInPrepare) throw new InvalidOperationException("prepare failed");
        return Task.FromResult(new PreparedWidget(Draw, NextChange));
    }

    private void Draw(SKCanvas canvas, SKRect box)
    {
        byte grey = Gray2.LevelToGrey[Gray2.DarkGrey];
        using var paint = new SKPaint { Color = new SKColor(grey, grey, grey) };
        // Larger than the box on purpose: the renderer has to clip it.
        var area = SKRect.Inflate(box, 20, 20);
        if (LeftHalfOnly) area.Right = box.MidX;
        canvas.Save(); // never restored: the renderer must cope with that
        canvas.DrawRect(area, paint);
        if (ThrowInDrawing) throw new InvalidOperationException("drawing failed");
    }
}

/// <summary>Collects the errors the app logs.</summary>
public sealed class ErrorLog : ILoggerProvider, ILogger
{
    public ConcurrentQueue<string> Errors { get; } = new();
    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel)) Errors.Enqueue(formatter(state, exception));
    }
    public void Dispose() { }
}

public class WidgetTests : IDisposable
{
    private readonly FakeWidget _fake = new();
    private readonly ErrorLog _log = new();
    private readonly TestApp _app;
    private readonly HttpClient _admin;

    public WidgetTests()
    {
        _app = new TestApp
        {
            ConfigureServices = services =>
            {
                services.AddSingleton<IWidget>(_fake);
                services.AddSingleton<ILoggerProvider>(_log);
            },
        };
        _admin = _app.Admin();
    }

    public void Dispose() { _admin.Dispose(); _app.Dispose(); }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static WidgetComponent Fake(int? background = Gray2.White) =>
        new() { Widget = "fake", X = 8, Y = 8, W = 80, H = 40, Background = background };

    private static TextComponent BlackBox(int x, int y, int w, int h) => new() { X = x, Y = y, W = w, H = h, Background = Gray2.Black };

    private static async Task<string[]> ErrorKeys(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        return [.. problem.GetProperty("errors").EnumerateObject().Select(p => p.Name)];
    }

    /// <summary>Saves the board and fetches it as the panel does: one level per pixel.</summary>
    private async Task<byte[]> PanelAsync(params BoardComponent[] components)
    {
        var token = await _app.CreateDeviceAsync("hall");
        await _app.SetBoardAsync("hall", components);
        using var device = _app.Device(token);
        var res = await device.GetAsync("/api/panel/hall");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return Gray2.Unpack(await res.Content.ReadAsByteArrayAsync());
    }

    private static byte At(byte[] levels, int x, int y) => levels[y * Gray2.Width + x];

    /// <summary>The empty frame of an 80×40 box at 8,8: outline and diagonals, nothing else.</summary>
    private static void AssertFrame(byte[] levels)
    {
        Assert.Equal(Gray2.Black, At(levels, 8, 8));
        Assert.Equal(Gray2.Black, At(levels, 87, 47));
        Assert.Equal(Gray2.Black, At(levels, 40, 8));
        Assert.Equal(Gray2.White, At(levels, 12, 28)); // inside, between the diagonals
        Assert.Equal(Gray2.White, At(levels, 48, 12));
        Assert.DoesNotContain(Gray2.DarkGrey, levels);
    }

    [Fact]
    public async Task WidgetBoard_IsSaved_AndReadBack()
    {
        await _app.CreateDeviceAsync("hall");
        var res = await _admin.PutAsync("/api/devices/hall/board", Json(
            """{"components":[{"type":"widget","widget":"fake","x":8,"y":8,"w":80,"h":40,"settings":{"mode":"b"}}]}"""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var c = (await _admin.GetFromJsonAsync<JsonElement>("/api/devices/hall/board")).GetProperty("components")[0];
        Assert.Equal("widget", c.GetProperty("type").GetString());
        Assert.Equal("fake", c.GetProperty("widget").GetString());
        Assert.Equal(80, c.GetProperty("w").GetInt32());
        Assert.Equal(Gray2.White, c.GetProperty("background").GetInt32());
        Assert.Equal("b", c.GetProperty("settings").GetProperty("mode").GetString());
    }

    [Theory]
    [InlineData(""" "widget":"nope" """, "components[0].widget")]
    [InlineData(""" "widget":"" """, "components[0].widget")]
    [InlineData(""" "widget":"fake","background":4 """, "components[0].background")]
    [InlineData(""" "widget":"fake","settings":{"mode":"z"} """, "components[0].settings.mode")]
    [InlineData(""" "widget":"fake","settings":{"mode":null} """, "components[0].settings.mode")]
    [InlineData(""" "widget":"fake","settings":{"foo":1} """, "components[0].settings.foo")]
    [InlineData(""" "widget":"fake","settings":null """, "components[0].settings")]
    [InlineData(""" "widget":"fake","settings":{"mode":"a","mode":"b"} """, "components[0].settings")]
    [InlineData(""" "widget":"fake","settings":[] """, "components[0].settings")]
    [InlineData(""" "widget":"fake","settings":{"mode":"\ud800"} """, "components[0].settings.mode")]
    [InlineData(""" "widget":"weather","settings":{"place":{"name":"B","latitude":1,"longitude":2,"Name":5}} """, "components[0].settings.place")]
    [InlineData(""" "widget":"weather","settings":{"place":{"name":"\ud800","latitude":1,"longitude":2}} """, "components[0].settings.place")]
    [InlineData(""" "widget":"fake","settings":{"\ud800":1} """, "components[0].settings")]
    public async Task InvalidWidget_Is400(string properties, string field)
    {
        await _app.CreateDeviceAsync("hall");
        var json = $$"""{"components":[{"type":"widget","w":80,"h":40,{{properties}}}]}""";
        foreach (var res in new[]
        {
            await _admin.PutAsync("/api/devices/hall/board", Json(json)),
            await _admin.PostAsync("/api/devices/hall/board/preview", Json(json)),
        })
        {
            var keys = await ErrorKeys(res);
            Assert.Equal([field], keys);
        }
        Assert.False(File.Exists(Path.Combine(_app.DataDir, "devices", "hall", "board.json")));
    }

    [Fact]
    public async Task Widget_IsDrawnInsideItsBox_InOrder()
    {
        var levels = await PanelAsync(Fake(), BlackBox(40, 16, 16, 16));
        Assert.Equal(Gray2.DarkGrey, At(levels, 8, 8));
        Assert.Equal(Gray2.DarkGrey, At(levels, 87, 47));
        Assert.Equal(Gray2.White, At(levels, 7, 8));
        Assert.Equal(Gray2.White, At(levels, 88, 47));
        Assert.Equal(Gray2.White, At(levels, 8, 48));
        Assert.Equal(Gray2.Black, At(levels, 48, 24)); // the later text box covers the widget
    }

    [Theory]
    [InlineData(null, Gray2.Black)]
    [InlineData((int)Gray2.LightGrey, Gray2.LightGrey)]
    public async Task NoBackground_KeepsWhatIsBelow(int? background, byte rightHalf)
    {
        _fake.LeftHalfOnly = true;
        var levels = await PanelAsync(BlackBox(0, 0, 200, 100), Fake(background));
        Assert.Equal(Gray2.DarkGrey, At(levels, 20, 20));
        Assert.Equal(rightHalf, At(levels, 70, 20));
    }

    [Fact]
    public async Task UnknownWidget_InSavedBoard_DrawsFrame_AndKeepsTheRest()
    {
        var levels = await PanelAsync(Fake() with { Widget = "gone" }, BlackBox(100, 8, 40, 40));
        AssertFrame(levels);
        Assert.Equal(Gray2.Black, At(levels, 120, 20));
        Assert.Contains(_log.Errors, e => e.Contains("gone"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThrowingWidget_DrawsFrame(bool inPrepare)
    {
        if (inPrepare) _fake.ThrowInPrepare = true;
        else _fake.ThrowInDrawing = true;
        var levels = await PanelAsync(Fake(Gray2.LightGrey));
        AssertFrame(levels);
        Assert.DoesNotContain(Gray2.LightGrey, levels);
        Assert.Contains(_log.Errors, e => e.Contains("fake"));
    }

    [Fact]
    public async Task Widgets_AreListed_WithTheirSettings()
    {
        var w = await ListedFakeAsync();
        Assert.Equal("fake", w.GetProperty("type").GetString());
        Assert.Equal("Fake", w.GetProperty("name").GetString());
        Assert.Equal(120, w.GetProperty("defaultWidth").GetInt32());
        Assert.Equal(60, w.GetProperty("defaultHeight").GetInt32());
        Assert.Equal("Fake data", w.GetProperty("credit").GetString());
        Assert.Equal("https://example.test/", w.GetProperty("creditUrl").GetString());
        Assert.Equal("flags", w.GetProperty("sharedSettings")[1].GetProperty("kind").GetString());
        Assert.Equal("Later", w.GetProperty("sharedSettings")[1].GetProperty("options")[1].GetProperty("label").GetString());
        Assert.Equal("mode", w.GetProperty("ownSettings")[0].GetProperty("name").GetString());
    }

    private async Task<JsonElement> ListedFakeAsync() =>
        (await _admin.GetFromJsonAsync<JsonElement>("/api/widgets")).EnumerateArray()
            .Single(w => w.GetProperty("type").GetString() == "fake");

    private async Task<string> SharedAsync() => JsonSerializer.Serialize((await ListedFakeAsync()).GetProperty("shared"));

    private const string Defaults = """{"unit":"c","parts":["now","later"],"place":null}""";
    private string SettingsFile => Path.Combine(_app.DataDir, "widgets", "fake.json");

    [Fact]
    public async Task SharedSettings_DefaultThenSaved()
    {
        Assert.Equal(Defaults, await SharedAsync());

        var res = await _admin.PutAsync("/api/widgets/fake/settings",
            Json("""{"unit":"f","place":{"name":"Haifa","latitude":32.8,"longitude":35}}"""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        const string saved = """{"unit":"f","parts":["now","later"],"place":{"name":"Haifa","latitude":32.8,"longitude":35}}""";
        Assert.Equal(saved, await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(saved, await SharedAsync());
        Assert.True(File.Exists(SettingsFile));

        // The widget gets them when it is drawn, with the own settings filled in.
        await PanelAsync(Fake());
        Assert.Equal(saved, _fake.Last!.Shared.ToJsonString());
        Assert.Equal("""{"mode":"a"}""", _fake.Last.Own.ToJsonString());
        Assert.Equal(_app.Time.Now, _fake.Last.Now);
    }

    [Theory]
    [InlineData("""{"unit":"k"}""", "unit")]
    [InlineData("""{"unit":1}""", "unit")]
    [InlineData("""{"parts":[]}""", "parts")]
    [InlineData("""{"parts":["now","now"]}""", "parts")]
    [InlineData("""{"parts":["never"]}""", "parts")]
    [InlineData("""{"parts":"now"}""", "parts")]
    [InlineData("""{"place":"Haifa"}""", "place")]
    [InlineData("""{"place":{"name":"","latitude":0,"longitude":0}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":90.5,"longitude":0}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":0,"longitude":-180.5}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":0}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":"0","longitude":0}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":1,"longitude":2,"Name":5}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":1,"longitude":2,"country":"IL"}}""", "place")]
    [InlineData("""{"place":{"name":"\ud800","latitude":1,"longitude":2}}""", "place")]
    [InlineData("""{"place":{"name":"x","latitude":1,"longitude":2,"\ud800":1}}""", "settings")]
    [InlineData("""{"unit":"\ud800"}""", "unit")]
    [InlineData("""{"parts":["now","\udc00"]}""", "parts")]
    [InlineData("""{"\ud800":1}""", "settings")]
    [InlineData("""{"foo":1}""", "foo")]
    [InlineData("""{"unit":"f","unit":"c"}""", "settings")]
    [InlineData("[]", "settings")]
    [InlineData("null", "settings")]
    [InlineData("not json", "settings")]
    public async Task InvalidSharedSettings_Is400_AndChangesNothing(string json, string field)
    {
        Assert.Equal([field], await ErrorKeys(await _admin.PutAsync("/api/widgets/fake/settings", Json(json))));
        Assert.False(File.Exists(SettingsFile));
        Assert.Equal(Defaults, await SharedAsync());
    }

    [Fact]
    public async Task SettingsOfUnknownWidget_Is404() =>
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PutAsync("/api/widgets/nope/settings", Json("{}"))).StatusCode);

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("null")]
    [InlineData("""{"unit":"f","unit":"c"}""")]
    [InlineData("""{"unit":"k"}""")]
    [InlineData("""{"unit":"\ud800"}""")]
    [InlineData("""{"place":{"name":"\ud800","latitude":1,"longitude":2}}""")]
    [InlineData("""{"parts":["\ud800"]}""")]
    [InlineData("""{"\ud800":1}""")]
    public async Task DamagedSharedSettings_FallBackToDefaults(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        await File.WriteAllTextAsync(SettingsFile, content, TestContext.Current.CancellationToken);
        Assert.Equal(Defaults, await SharedAsync());
        Assert.Contains(_log.Errors, e => e.Contains("fake"));
    }

    [Fact]
    public async Task Panel_DoesNotAllowWaiting_PreviewDoes()
    {
        await PanelAsync(Fake());
        Assert.False(_fake.Last!.MayWait);

        var preview = await _admin.PostAsync("/api/devices/hall/board/preview",
            Json("""{"components":[{"type":"widget","widget":"fake","w":80,"h":40}]}"""));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.True(_fake.Last.MayWait);

        await _admin.GetByteArrayAsync("/api/devices/hall/board.png");
        Assert.True(_fake.Last.MayWait);
    }

    [Theory]
    [InlineData("GET", "/api/widgets")]
    [InlineData("PUT", "/api/widgets/fake/settings")]
    public async Task WidgetEndpoints_NeedTheAdminKey(string method, string path)
    {
        using var client = _app.CreateClient();
        var res = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "GET" ? null : Json("{}") });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Widget_GetsThePanelsTimeZone()
    {
        var token = await _app.CreateDeviceAsync("hall", new { timeZone = "Asia/Tokyo" });
        await _app.SetBoardAsync("hall", Fake());
        using var device = _app.Device(token);
        await device.GetAsync("/api/panel/hall");
        Assert.Equal("Asia/Tokyo", _fake.Last!.TimeZone.Id);
    }

    [Theory]
    [InlineData(5, "360")]     // the change and a minute more, because the panel's timer isn't exact
    [InlineData(20, null)]     // the regular wake after 15 minutes comes first
    [InlineData(null, null)]
    public async Task NextChange_OfAWidget_MovesTheWake(int? minutes, string? nextInterval)
    {
        if (minutes is { } m) _fake.NextChange = _app.Time.Now.AddMinutes(m);
        var token = await _app.CreateDeviceAsync("hall", new { intervalSeconds = 900 });
        await _app.SetBoardAsync("hall", Fake(), Fake());
        using var device = _app.Device(token);
        var res = await device.GetAsync("/api/panel/hall");
        Assert.Equal(nextInterval, res.Headers.TryGetValues("X-Next-Interval", out var v) ? v.Single() : null);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", true)]
    [InlineData("null", false)]
    [InlineData("\"true\"", false)]
    [InlineData("1", false)]
    public void Toggle_IsTrueOrFalse(string json, bool valid) =>
        Assert.Equal(valid, new WidgetSetting("t", "T", SettingKind.Toggle, true).Error(JsonNode.Parse(json)) is null);

    public static TheoryData<string?, bool> Links => new()
    {
        { "", true },
        { "https://example.test/a.ics?key=1", true },
        { "http://192.168.1.5:8080/a.ics", true },
        { "webcal://example.test/a.ics", true },
        { "HTTPS://EXAMPLE.TEST/a.ics", true },
        { null, false },
        { "ftp://example.test/a.ics", false },
        { "file:///etc/passwd", false },
        { "/etc/passwd", false },
        { "example.test/a.ics", false },
        { "https://", false },
        { "https://example.test/a b", false },
        { "https://example.test/a\nb", false },
        { "https://example.test/" + new string('a', 979), true },   // 1000 characters
        { "https://example.test/" + new string('a', 980), false },
    };

    [Theory]
    [MemberData(nameof(Links))]
    public void Links_AreAddresses(string? value, bool valid)
    {
        var setting = new WidgetSetting("l", "L", SettingKind.Links, new JsonArray());
        Assert.Equal(valid, setting.Error(value) is null); // a single one, without a list
        Assert.Equal(valid, setting.Error(new JsonArray("https://example.test/", value)) is null);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void Links_AreLimited(int count, bool valid) => Assert.Equal(valid, new WidgetSetting("l", "L", SettingKind.Links, new JsonArray())
        .Error(new JsonArray([.. Enumerable.Repeat("https://example.test/", count).Select(l => (JsonNode)l)])) is null);

    [Theory]
    [InlineData("-90", true)]
    [InlineData("0", true)]
    [InlineData("3.25", true)]
    [InlineData("1e9", true)]
    [InlineData("1.1e9", false)]
    [InlineData("1e999", false)]
    [InlineData("\"5\"", false)]
    [InlineData("null", false)]
    [InlineData("[1]", false)]
    public void Number_IsANumberWithinTheLimits(string json, bool valid) =>
        Assert.Equal(valid, new WidgetSetting("n", "N", SettingKind.Number, 0).Error(JsonNode.Parse(json)) is null);

    [Theory]
    [InlineData("\"board.signal\"", true)]
    [InlineData("\"not.there\"", true)] // it may come back; the widget shows that it has no value
    [InlineData("\"\"", false)]
    [InlineData("\"{time}\"", false)]
    [InlineData("\"a b\"", false)]
    [InlineData("\"time\\n\"", false)]
    [InlineData("null", false)]
    [InlineData("1", false)]
    public void Parameter_IsAName(string json, bool valid) =>
        Assert.Equal(valid, new WidgetSetting("p", "P", SettingKind.Parameter, "time").Error(JsonNode.Parse(json)) is null);
}
