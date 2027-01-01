using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Widgets;
using WallIServer.Widgets.Weather;

namespace WallIServer.Tests;

/// <summary>
/// The weather widget through the API. Images are compared with the same board drawn directly with what
/// the widget is expected to show.
/// </summary>
public class WeatherWidgetTests : IDisposable
{
    private static readonly Place Berlin = new("Berlin", 52.52, 13.41);
    private static readonly Place Haifa = new("Haifa", 32.81, 34.99);
    private static readonly IReadOnlyList<WeatherPart> AllParts = Enum.GetValues<WeatherPart>();

    private readonly TestApp _app;
    private readonly HttpClient _admin;
    private readonly WeatherData _weather;
    private string? _token;

    public WeatherWidgetTests() : this(new TestApp()) { }

    private WeatherWidgetTests(TestApp app)
    {
        _app = app;
        _admin = app.Admin();
        _weather = SampleWeather.Data(app.Time.Now); // 13:00 in Berlin
        app.Weather.Answer = _weather;
    }

    public void Dispose() { _admin.Dispose(); _app.Dispose(); }

    private FakeWeatherSource Source => _app.Weather;
    private void Pass(double minutes) => _app.Time.Now += TimeSpan.FromMinutes(minutes);

    private static JsonNode Node(Place place) => JsonSerializer.SerializeToNode(place, JsonSerializerOptions.Web)!;

    private static WidgetComponent Weather(Place? place = null, params string[] parts)
    {
        var settings = new JsonObject();
        if (place is not null) settings["place"] = Node(place);
        if (parts.Length > 0) settings["parts"] = new JsonArray([.. parts.Select(p => (JsonNode)p)]);
        return new() { Widget = "weather", X = 8, Y = 8, W = 296, H = 248, Settings = settings };
    }

    private async Task SetSharedAsync(JsonObject values)
    {
        var res = await _admin.PutAsJsonAsync("/api/widgets/weather/settings", values);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    /// <summary>The board drawn with these drawings, by component index.</summary>
    private static byte[] Drawn(Dictionary<int, WidgetDrawing> drawings, params BoardComponent[] components) =>
        BoardRenderer.Render(new Board { Components = components }, new Dictionary<string, Parameter>(),
            new Dictionary<string, byte[]>(), drawings);

    private static byte[] Message(string message) =>
        Drawn(new() { [0] = (canvas, box) => WidgetCanvas.Message(canvas, box, message) }, Weather());

    /// <summary>The weather of the test as it looks now.</summary>
    private byte[] Shown(string? asOf = null, WeatherUnits? units = null, IReadOnlyList<WeatherPart>? parts = null,
        WeatherData? data = null)
    {
        data ??= _weather;
        var view = WeatherView.Create(data, units ?? SampleWeather.Metric, _app.Time.Now, asOf is null ? data.FetchedAt : _app.Time.Now);
        return Drawn(new() { [0] = (canvas, box) => WeatherDrawing.Draw(canvas, box, view, parts ?? AllParts, asOf) }, Weather());
    }

    private async Task<HttpResponseMessage> PollAsync(string? etag = null, params BoardComponent[] components)
    {
        _token ??= await _app.CreateDeviceAsync("hall");
        if (components.Length > 0) await _app.SetBoardAsync("hall", components);
        using var device = _app.Device(_token);
        if (etag is not null) device.DefaultRequestHeaders.TryAddWithoutValidation("If-None-Match", etag);
        return await device.GetAsync("/api/panel/hall");
    }

    private async Task<byte[]> PanelAsync(params BoardComponent[] components)
    {
        var res = await PollAsync(null, components);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsByteArrayAsync();
    }

    /// <summary>The editor's preview of a board, as PNG.</summary>
    private async Task<byte[]> PreviewAsync(params WidgetComponent[] components)
    {
        _token ??= await _app.CreateDeviceAsync("hall");
        var board = new Board { Components = components };
        var res = await _admin.PostAsync("/api/devices/hall/board/preview",
            new StringContent(JsonSerializer.Serialize(board, Board.JsonOptions), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsByteArrayAsync();
    }

    [Fact]
    public async Task Weather_IsListed()
    {
        var w = Assert.Single((await _admin.GetFromJsonAsync<JsonElement>("/api/widgets")).EnumerateArray(),
            w => w.GetProperty("type").GetString() == "weather");
        Assert.Equal("Weather", w.GetProperty("name").GetString());
        Assert.Equal(296, w.GetProperty("defaultWidth").GetInt32());
        Assert.Equal(248, w.GetProperty("defaultHeight").GetInt32());
        Assert.Equal("Weather data by Open-Meteo.com", w.GetProperty("credit").GetString());
        Assert.Equal("https://open-meteo.com/", w.GetProperty("creditUrl").GetString());
        Assert.Equal(5, w.GetProperty("sharedSettings").GetArrayLength());
        Assert.Equal(2, w.GetProperty("ownSettings").GetArrayLength());
    }

    [Fact]
    public async Task NoPlace_SaysChooseAPlace()
    {
        Assert.Equal(Message("Choose a place"), await PanelAsync(Weather()));
        Assert.Equal(PngPreview.Render(Message("Choose a place")), await PreviewAsync(Weather()));
        Assert.Equal(0, Source.Calls);
    }

    [Fact]
    public async Task Preview_FetchesANewPlace()
    {
        var preview = await PreviewAsync(Weather(Berlin));

        Assert.Equal(PngPreview.Render(Shown()), preview);
        Assert.Equal(1, Source.Calls);
    }

    /// <summary>The same test, with a widget that waits this long for new weather.</summary>
    private static WeatherWidgetTests Waiting(TimeSpan wait) => new(new TestApp
    {
        ConfigureServices = services =>
        {
            services.Remove(services.Single(s => s.ImplementationType == typeof(WeatherWidget)));
            services.AddSingleton<IWidget>(sp => new WeatherWidget(sp.GetRequiredService<WeatherCache>(), wait));
        },
    });

    [Fact]
    public async Task Preview_GivesUpAfterTheWait()
    {
        using var test = Waiting(TimeSpan.FromMilliseconds(50));
        test.Source.Delay = _ => new TaskCompletionSource().Task; // never answers

        Assert.Equal(PngPreview.Render(Message("No data")), await test.PreviewAsync(Weather(Berlin)));
        Assert.Equal(1, test.Source.Calls);
    }

    [Fact]
    public async Task Preview_WaitsForAllNewPlacesAtOnce()
    {
        using var test = Waiting(TimeSpan.FromSeconds(10));
        // No fetch answers before all three have started: one after another, the first two would give up.
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        test.Source.Delay = _ =>
        {
            if (test.Source.Calls == 3) allStarted.TrySetResult();
            return allStarted.Task;
        };
        Place[] places = [Berlin, Haifa, new("Oslo", 59.91, 10.75)];
        WidgetComponent[] components = [.. places.Select((p, i) => Weather(p) with { X = i * 264, W = 256 })];

        var preview = await test.PreviewAsync(components);

        var view = WeatherView.Create(_weather, SampleWeather.Metric, _app.Time.Now);
        WidgetDrawing shown = (canvas, box) => WeatherDrawing.Draw(canvas, box, view, AllParts, null);
        Assert.Equal(PngPreview.Render(Drawn(new() { [0] = shown, [1] = shown, [2] = shown }, components)), preview);
        Assert.Equal(3, test.Source.Calls);
    }

    [Fact]
    public async Task Preview_RefetchesWeatherThatIsTooOld()
    {
        await PreviewAsync(Weather(Berlin));
        Pass(6 * 60 + 1);
        var newer = SampleWeather.Data(_app.Time.Now, code: 63);
        Source.Answer = newer;

        Assert.Equal(PngPreview.Render(Shown(data: newer)), await PreviewAsync(Weather(Berlin)));
        Assert.Equal(2, Source.Calls);

        Pass(6 * 60 + 1);
        Source.Failure = new WeatherException("down");
        Assert.Equal(PngPreview.Render(Message("No data")), await PreviewAsync(Weather(Berlin)));
        Assert.Equal(3, Source.Calls);
    }

    [Fact]
    public async Task Panel_NeverFetches()
    {
        var text = new TextComponent { X = 400, Y = 8, W = 200, H = 80, Text = "Hello", Size = 40 };

        var body = await PanelAsync(Weather(Berlin), text);

        Assert.Equal(Drawn(new() { [0] = (canvas, box) => WidgetCanvas.Message(canvas, box, "No data") }, Weather(), text), body);
        Assert.NotEqual(Message("No data"), body); // the text is there
        Assert.Equal(0, Source.Calls);
    }

    [Fact]
    public async Task OwnPlace_WinsOverDefault()
    {
        await SetSharedAsync(new() { ["place"] = Node(Berlin) });

        await PreviewAsync(Weather(Haifa));

        Assert.Equal([Haifa], Source.Fetched);
    }

    [Fact]
    public async Task SharedPlaceAndUnits_AreUsed()
    {
        await SetSharedAsync(new() { ["place"] = Node(Berlin), ["temperature"] = "f", ["wind"] = "mph", ["pressure"] = "inhg" });

        var preview = await PreviewAsync(Weather());

        Assert.Equal(PngPreview.Render(Shown(units: new("f", "mph", "inhg"))), preview);
        Assert.Equal([Berlin], Source.Fetched);
    }

    [Fact]
    public async Task Parts_KeepTheirOrder_HoweverSaved()
    {
        await PreviewAsync(Weather(Berlin));

        var body = await PanelAsync(Weather(Berlin, "forecast", "now"));

        Assert.Equal(Shown(parts: [WeatherPart.Now, WeatherPart.Forecast]), body);
    }

    [Fact]
    public async Task Outage()
    {
        await PreviewAsync(Weather(Berlin));
        Source.Failure = new WeatherException("down");

        Pass(60); // two fetch intervals: not yet old
        Assert.Equal(Shown(), await PanelAsync(Weather(Berlin)));
        Pass(1);
        Assert.Equal(Shown(asOf: "as of 13:00"), await PanelAsync());
        Pass(5 * 60 - 1); // 6 h
        Assert.Equal(Shown(asOf: "as of 13:00"), await PanelAsync());
        Pass(1);
        Assert.Equal(Message("No data"), await PanelAsync());
    }

    [Fact]
    public async Task AsOf_FollowsTheFetchInterval()
    {
        await SetSharedAsync(new() { ["refreshMinutes"] = "60" });
        await PreviewAsync(Weather(Berlin));

        Pass(120);
        Assert.Equal(Shown(), await PanelAsync(Weather(Berlin)));
        Pass(1);
        Assert.Equal(Shown(asOf: "as of 13:00"), await PanelAsync());
    }

    [Fact]
    public async Task AsOf_ComesAnHourAfterALongInterval()
    {
        await SetSharedAsync(new() { ["refreshMinutes"] = "180" });
        await PreviewAsync(Weather(Berlin));

        Pass(4 * 60);
        Assert.Equal(Shown(), await PanelAsync(Weather(Berlin)));
        Pass(1);
        Assert.Equal(Shown(asOf: "as of 13:00"), await PanelAsync());
    }

    [Fact]
    public async Task UnchangedWeather_Gives304()
    {
        await PreviewAsync(Weather(Berlin));
        var first = await PollAsync(null, Weather(Berlin));
        Pass(31);
        var cache = _app.Services.GetRequiredService<WeatherCache>();
        await cache.RefreshAsync(Berlin, TimeSpan.FromMinutes(30), TestContext.Current.CancellationToken);
        Assert.Equal(2, Source.Calls); // fetched again, with the same weather

        var second = await PollAsync(first.Headers.ETag!.Tag);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task HoursMoveOn_OnlyWithNewWeather()
    {
        await SetSharedAsync(new() { ["refreshMinutes"] = "240" });
        await PreviewAsync(Weather(Berlin));
        var first = await PollAsync(null, Weather(Berlin));
        Pass(239); // still the same day

        var second = await PollAsync(first.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);

        Pass(1);
        Source.Answer = SampleWeather.Data(_app.Time.Now);
        var cache = _app.Services.GetRequiredService<WeatherCache>();
        await cache.RefreshAsync(Berlin, TimeSpan.FromMinutes(240), TestContext.Current.CancellationToken);
        Assert.Equal(Shown(data: Source.Answer), await PanelAsync());
    }

    [Theory]
    [InlineData(false, "full")]
    [InlineData(true, "fast")]
    public async Task NewWeather_RefreshesFast_WhenDithered(bool dither, string refresh)
    {
        await PreviewAsync(Weather(Berlin));
        var first = await PollAsync(null, Weather(Berlin) with { Dither = dither });
        Pass(61);
        Source.Answer = SampleWeather.Data(_app.Time.Now, code: 63);
        var cache = _app.Services.GetRequiredService<WeatherCache>();
        await cache.RefreshAsync(Berlin, TimeSpan.FromMinutes(30), TestContext.Current.CancellationToken);

        var second = await PollAsync(first.Headers.ETag!.Tag);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(refresh, Assert.Single(second.Headers.GetValues("X-Refresh")));
    }

    [Fact]
    public async Task Weather_DoesNotChangeTheNextWake()
    {
        await PreviewAsync(Weather(Berlin));

        var res = await PollAsync(null, Weather(Berlin));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.False(res.Headers.Contains("X-Next-Interval"));
    }
}
