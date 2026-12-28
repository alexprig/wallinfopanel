using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WallIServer.Boards;
using WallIServer.Widgets;
using WallIServer.Widgets.Weather;

namespace WallIServer.Tests;

/// <summary>Reading the answers of Open-Meteo. Nothing here goes to the internet.</summary>
public class OpenMeteoClientTests
{
    private static readonly Place Berlin = new("Berlin", 52.52437, 13.41053);
    private static string Sample => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "open-meteo.json"));

    /// <summary>Answers every request with one text and keeps the addresses asked for.</summary>
    private sealed class Server(Func<HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Asked { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer());
        }
    }

    private static Server Answers(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static OpenMeteoClient Client(Server server) =>
        new(server, new FakeTime(new DateTimeOffset(2026, 12, 28, 18, 0, 0, TimeSpan.Zero)));

    private static Task<WeatherData> FetchAsync(string body) => Client(Answers(body)).FetchAsync(Berlin, default);

    private static DateTimeOffset Unix(JsonElement seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds.GetInt64());

    [Fact]
    public async Task Parses_RealAnswer()
    {
        var data = await FetchAsync(Sample);
        var file = JsonDocument.Parse(Sample).RootElement;

        Assert.Equal(new DateTimeOffset(2026, 12, 28, 18, 0, 0, TimeSpan.Zero), data.FetchedAt);
        Assert.Equal("Europe/Berlin", data.TimeZone);

        var c = file.GetProperty("current");
        Assert.Equal(new CurrentWeather(c.GetProperty("temperature_2m").GetDouble(), c.GetProperty("apparent_temperature").GetDouble(),
            c.GetProperty("relative_humidity_2m").GetInt32(), c.GetProperty("weather_code").GetInt32(), c.GetProperty("is_day").GetInt32() == 1,
            c.GetProperty("pressure_msl").GetDouble(), c.GetProperty("wind_speed_10m").GetDouble(), c.GetProperty("wind_direction_10m").GetInt32()),
            data.Current);

        var h = file.GetProperty("hourly");
        Assert.Equal(24, data.Hours.Count);
        Assert.Equal(Enumerable.Range(0, 24).Select(i => new HourWeather(Unix(h.GetProperty("time")[i]),
            h.GetProperty("temperature_2m")[i].GetDouble(), h.GetProperty("precipitation_probability")[i].GetInt32())), data.Hours);

        var d = file.GetProperty("daily");
        Assert.Equal(6, data.Days.Count);
        Assert.Equal(Enumerable.Range(0, 6).Select(i => new DayWeather(Unix(d.GetProperty("time")[i]),
            d.GetProperty("weather_code")[i].GetInt32(), d.GetProperty("temperature_2m_max")[i].GetDouble(),
            d.GetProperty("temperature_2m_min")[i].GetDouble(), d.GetProperty("uv_index_max")[i].GetDouble())), data.Days);
    }

    [Fact]
    public async Task Parses_NullRainAndUv()
    {
        var file = JsonNode.Parse(Sample)!;
        file["hourly"]!["precipitation_probability"]![1] = null;
        file["daily"]!["uv_index_max"]![2] = null;

        var data = await FetchAsync(file.ToJsonString());

        Assert.Null(data.Hours[1].RainChance);
        Assert.NotNull(data.Hours[0].RainChance);
        Assert.Null(data.Days[2].Uv);
        Assert.NotNull(data.Days[1].Uv);
    }

    [Fact]
    public async Task DayStarts_AreLocalMidnight_AfterASummerTimeChange()
    {
        // Open-Meteo counts every day with today's offset; summer time starts on 2027-03-28.
        var file = JsonNode.Parse(Sample)!;
        var winter = TimeSpan.FromHours(1);
        file["daily"]!["time"]![0] = new DateTimeOffset(2027, 3, 28, 0, 0, 0, winter).ToUnixTimeSeconds();
        file["daily"]!["time"]![1] = new DateTimeOffset(2027, 3, 29, 0, 0, 0, winter).ToUnixTimeSeconds();

        var data = await FetchAsync(file.ToJsonString());

        Assert.Equal(new DateTimeOffset(2027, 3, 28, 0, 0, 0, winter), data.Days[0].Start);
        Assert.Equal(new DateTimeOffset(2027, 3, 29, 0, 0, 0, TimeSpan.FromHours(2)), data.Days[1].Start);
    }

    [Fact]
    public async Task Request_RoundsCoordinates_AndUsesDots()
    {
        var server = Answers(Sample);
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try { await Client(server).FetchAsync(Berlin, default); }
        finally { CultureInfo.CurrentCulture = culture; }

        Assert.Equal("https://api.open-meteo.com/v1/forecast?latitude=52.52&longitude=13.41"
            + "&timezone=auto&timeformat=unixtime&wind_speed_unit=ms&forecast_hours=24&forecast_days=6"
            + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day,pressure_msl,wind_speed_10m,wind_direction_10m"
            + "&hourly=temperature_2m,precipitation_probability"
            + "&daily=weather_code,temperature_2m_max,temperature_2m_min,uv_index_max", Assert.Single(server.Asked));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "null")]
    public async Task BadAnswers_BecomeWeatherException(HttpStatusCode status, string body)
    {
        var client = Client(Answers(body, status));
        await Assert.ThrowsAsync<WeatherException>(() => client.FetchAsync(Berlin, default));
        if (body != "{}" || status != HttpStatusCode.OK) // {} is a search without matches
            await Assert.ThrowsAsync<WeatherException>(() => client.SearchAsync("Berlin", default));
    }

    [Fact]
    public async Task Timeout_BecomesWeatherException()
    {
        var client = Client(new Server(() => throw new TaskCanceledException("timed out")));
        await Assert.ThrowsAsync<WeatherException>(() => client.FetchAsync(Berlin, default));
    }

    [Fact]
    public async Task Cancelling_IsNotAWeatherException() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Client(Answers(Sample)).FetchAsync(Berlin, new CancellationToken(canceled: true)));

    [Fact]
    public async Task Search_ReturnsPlaces_WithTheRegionsTheyHave()
    {
        var server = Answers("""
            {"results":[
              {"name":"Haifa","latitude":32.81,"longitude":34.99,"admin1":"Haifa District","country":"Israel"},
              {"name":"A","latitude":1,"longitude":2,"country":"Chile"},
              {"name":"B","latitude":3,"longitude":4,"admin1":"Bavaria"},
              {"name":"C","latitude":5,"longitude":6}
            ]}
            """);

        var places = await Client(server).SearchAsync("Tel Aviv & co", default);

        Assert.Equal(
        [
            new PlaceResult("Haifa", "Haifa District, Israel", 32.81, 34.99),
            new PlaceResult("A", "Chile", 1, 2),
            new PlaceResult("B", "Bavaria", 3, 4),
            new PlaceResult("C", "", 5, 6),
        ], places);
        Assert.Equal("https://geocoding-api.open-meteo.com/v1/search?name=Tel%20Aviv%20%26%20co&count=8&language=en&format=json",
            Assert.Single(server.Asked));
    }

    [Fact]
    public async Task Search_WithoutResults_IsEmpty() =>
        Assert.Empty(await Client(Answers("""{"generationtime_ms":0.5}""")).SearchAsync("Nowhere", default));
}

/// <summary>A widget of the weather type with its settings and no drawing.</summary>
internal sealed class StubWeatherWidget : IWidget
{
    public string Type => WeatherSettings.Type;
    public string Name => "Weather";
    public int DefaultWidth => 296;
    public int DefaultHeight => 248;
    public string? Credit => null;
    public string? CreditUrl => null;
    public IReadOnlyList<WidgetSetting> SharedSettings => WeatherSettings.Shared;
    public IReadOnlyList<WidgetSetting> OwnSettings => WeatherSettings.Own;
    public Task<WidgetDrawing> PrepareAsync(WidgetContext context, CancellationToken ct) =>
        Task.FromResult<WidgetDrawing>((_, _) => { });
}

public class WeatherDataTests : IDisposable
{
    private static readonly Place Berlin = new("Berlin", 52.52, 13.41);
    private static readonly Place Haifa = new("Haifa", 32.81, 34.99);
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30); // only reached when a test fails

    private readonly ErrorLog _log = new();
    private readonly TestApp _app;

    public WeatherDataTests() => _app = new TestApp
    {
        ConfigureServices = services =>
        {
            services.AddSingleton<IWidget, StubWeatherWidget>();
            services.AddSingleton<ILoggerProvider>(_log);
        },
    };

    public void Dispose() => _app.Dispose();

    private FakeWeatherSource Source => _app.Weather;
    private WeatherCache Cache => _app.Services.GetRequiredService<WeatherCache>();
    private WeatherCache NewCache() => ActivatorUtilities.CreateInstance<WeatherCache>(_app.Services);
    private WeatherRefresher Refresher() => ActivatorUtilities.CreateInstance<WeatherRefresher>(_app.Services);
    private string CacheFile(string name) => Path.Combine(_app.DataDir, "widgets", "weather", name);
    private void Pass(double minutes) => _app.Time.Now += TimeSpan.FromMinutes(minutes);

    private Task<WeatherData?> ReadAsync(Place place) => Cache.ReadAsync(place, default);
    private Task RefreshAsync(Place place) => Cache.RefreshAsync(place, HalfHour, default);

    [Fact]
    public void Requests_GiveUpAfter10Seconds() => Assert.Equal(TimeSpan.FromSeconds(10),
        _app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(OpenMeteoClient.HttpClientName).Timeout);

    [Fact]
    public async Task Refresh_FetchesOnlyWhenOld()
    {
        Assert.Null(await ReadAsync(Berlin));
        await RefreshAsync(Berlin);
        Pass(29);
        await RefreshAsync(Berlin);
        Assert.Equal(1, Source.Calls);

        Pass(2);
        await RefreshAsync(Berlin);
        Assert.Equal(2, Source.Calls);
        Assert.Equal(_app.Time.Now, (await ReadAsync(Berlin))!.FetchedAt);
    }

    [Fact]
    public async Task FailedFetch_KeepsOldData_AndPauses2Minutes()
    {
        await RefreshAsync(Berlin);
        var first = _app.Time.Now;
        Pass(31);
        Source.Failure = new WeatherException("down");

        await RefreshAsync(Berlin);
        Assert.Equal(2, Source.Calls);
        Assert.Equal(first, (await ReadAsync(Berlin))!.FetchedAt);

        Source.Failure = null;
        Pass(1.9);
        await RefreshAsync(Berlin);
        Assert.Equal(first, (await Cache.ReadOrFetchAsync(Berlin, Long, default))!.FetchedAt);
        Assert.Equal(2, Source.Calls);

        Pass(0.2);
        await RefreshAsync(Berlin);
        Assert.Equal(3, Source.Calls);
        Assert.Equal(_app.Time.Now, (await ReadAsync(Berlin))!.FetchedAt);
    }

    [Fact]
    public async Task ReadOrFetch_OfAFailingPlace_IsNull_AndPauses()
    {
        Source.Failure = new WeatherException("down");
        Assert.Null(await Cache.ReadOrFetchAsync(Berlin, Long, default));
        Assert.Null(await Cache.ReadOrFetchAsync(Berlin, Long, default));
        Assert.Equal(1, Source.Calls);
    }

    [Fact]
    public async Task Cache_SurvivesRestart()
    {
        var fetched = await Cache.ReadOrFetchAsync(new Place("Berlin", 52.52437, 13.41053), Long, default);
        Assert.True(File.Exists(CacheFile("52.52_13.41.json")));

        var again = await NewCache().ReadAsync(Berlin, default);

        Assert.Equal(fetched!.FetchedAt, again!.FetchedAt);
        Assert.Equal(fetched.TimeZone, again.TimeZone);
        Assert.Equal(fetched.Current, again.Current);
        Assert.Equal(fetched.Hours, again.Hours);
        Assert.Equal(fetched.Days, again.Days);
        Assert.Equal(1, Source.Calls);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task DamagedCacheFile_CountsAsMissing(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CacheFile("x"))!);
        await File.WriteAllTextAsync(CacheFile("52.52_13.41.json"), content);

        Assert.Null(await ReadAsync(Berlin));
        await RefreshAsync(Berlin);

        Assert.NotNull(await NewCache().ReadAsync(Berlin, default));
    }

    [Fact]
    public async Task ParallelReads_FetchOnce()
    {
        var answer = new TaskCompletionSource();
        Source.Delay = _ => answer.Task;

        var reads = Enumerable.Range(0, 5).Select(_ => Cache.ReadOrFetchAsync(Berlin, Long, default)).ToList();
        answer.SetResult();

        Assert.All(await Task.WhenAll(reads), Assert.NotNull);
        Assert.Equal(1, Source.Calls);
    }

    [Fact]
    public async Task GivingUp_DoesNotStopTheFetchForOthers()
    {
        var answer = new TaskCompletionSource();
        Source.Delay = _ => answer.Task;
        var patient = Cache.ReadOrFetchAsync(Berlin, Long, default);

        Assert.Null(await Cache.ReadOrFetchAsync(Berlin, TimeSpan.FromMilliseconds(1), default));
        using var cancel = new CancellationTokenSource();
        var cancelled = Cache.ReadOrFetchAsync(Berlin, Long, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        answer.SetResult();

        Assert.NotNull(await patient);
        Assert.Equal(1, Source.Calls);
    }

    [Fact]
    public async Task ASlowPlace_DoesNotBlockAnother()
    {
        var answer = new TaskCompletionSource();
        Source.Delay = place => place == Berlin ? answer.Task : Task.CompletedTask;
        var slow = Cache.ReadOrFetchAsync(Berlin, Long, default);

        Assert.NotNull(await Cache.ReadOrFetchAsync(Haifa, Long, default));
        Assert.False(slow.IsCompleted);
        answer.SetResult();
        Assert.NotNull(await slow);
    }

    [Fact]
    public async Task Shutdown_CancelsTheFetch()
    {
        Source.Delay = _ => new TaskCompletionSource().Task; // never answers
        var read = Cache.ReadOrFetchAsync(Berlin, Timeout.InfiniteTimeSpan, default);

        _app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        Assert.Null(await read.WaitAsync(Long));
    }

    [Fact]
    public async Task DeleteOlderThan_RemovesOldWeatherOnly()
    {
        await RefreshAsync(Berlin);
        Pass(23 * 60);
        await RefreshAsync(Haifa);
        Pass(2 * 60);

        Cache.DeleteOlderThan(TimeSpan.FromHours(24));

        Assert.False(File.Exists(CacheFile("52.52_13.41.json")));
        Assert.Null(await ReadAsync(Berlin));
        Assert.True(File.Exists(CacheFile("32.81_34.99.json")));
        Assert.NotNull(await ReadAsync(Haifa));
    }

    private static WidgetComponent Weather(Place? place = null) => new()
    {
        Widget = "weather", W = 296, H = 248,
        Settings = place is null ? [] : new JsonObject { ["place"] = Node(place) },
    };

    private static JsonNode Node(Place place) => JsonSerializer.SerializeToNode(place, JsonSerializerOptions.Web)!;

    private async Task SetSharedAsync(Place? place, string refreshMinutes = "30") =>
        await _app.Services.GetRequiredService<WidgetSettingsStore>().SaveAsync(new StubWeatherWidget(),
            new JsonObject { ["place"] = place is null ? null : Node(place), ["refreshMinutes"] = refreshMinutes });

    private async Task BoardAsync(string id, params BoardComponent[] components)
    {
        await _app.CreateDeviceAsync(id);
        await _app.SetBoardAsync(id, components);
    }

    [Fact]
    public async Task RunOnce_FetchesPlacesOnBoards_OnceEach()
    {
        await SetSharedAsync(Berlin);
        await BoardAsync("hall", Weather(Haifa), Weather());
        await BoardAsync("desk", Weather());

        await Refresher().RunOnceAsync(default);

        Assert.Equal([Berlin, Haifa], Source.Fetched.OrderBy(p => p.Name));
        Assert.NotNull(await ReadAsync(Haifa));
    }

    [Fact]
    public async Task RunOnce_WithoutWidgetsOrPlaces_FetchesNothing()
    {
        await SetSharedAsync(Berlin);
        await BoardAsync("hall", new TextComponent { W = 10, H = 10 });
        await Refresher().RunOnceAsync(default);

        await SetSharedAsync(null);
        await BoardAsync("desk", Weather());
        await Refresher().RunOnceAsync(default);

        Assert.Equal(0, Source.Calls);
    }

    [Fact]
    public async Task RunOnce_UsesTheSharedInterval()
    {
        await SetSharedAsync(Berlin, refreshMinutes: "60");
        await BoardAsync("hall", Weather());
        await Refresher().RunOnceAsync(default);
        Pass(59);
        await Refresher().RunOnceAsync(default);
        Assert.Equal(1, Source.Calls);

        Pass(2);
        await Refresher().RunOnceAsync(default);
        Assert.Equal(2, Source.Calls);
    }

    [Fact]
    public async Task RunOnce_GoesOnPastAFailingPlaceAndADamagedBoard()
    {
        await BoardAsync("aaa", Weather(Berlin));
        await File.WriteAllTextAsync(Path.Combine(_app.DataDir, "devices", "aaa", "board.json"), "not json");
        await BoardAsync("bbb", Weather(Berlin));
        await BoardAsync("ccc", Weather(Haifa));
        Source.Delay = place => place == Berlin ? Task.FromException(new WeatherException("down")) : Task.CompletedTask;

        await Refresher().RunOnceAsync(default);

        Assert.NotNull(await ReadAsync(Haifa));
        Assert.Equal(2, Source.Calls);
        Assert.Contains(_log.Errors, e => e.Contains("aaa"));
    }

    [Fact]
    public async Task RunOnce_DeletesWeatherOlderThanADay()
    {
        await RefreshAsync(Haifa);
        Pass(25 * 60);

        await Refresher().RunOnceAsync(default);

        Assert.False(File.Exists(CacheFile("32.81_34.99.json")));
    }

    [Fact]
    public async Task Refresher_RunsAtStart()
    {
        await SetSharedAsync(Berlin);
        await BoardAsync("hall", Weather());
        var fetched = new TaskCompletionSource();
        Source.Delay = _ => { fetched.TrySetResult(); return Task.CompletedTask; };
        using var refresher = Refresher();

        await refresher.StartAsync(default);
        await fetched.Task.WaitAsync(Long);
        await refresher.StopAsync(default);
    }

    [Fact]
    public async Task PlaceSearch_ReturnsResults()
    {
        Source.Results = [new("Haifa", "Haifa District, Israel", 32.81, 34.99)];
        using var admin = _app.Admin();

        var json = await admin.GetStringAsync("/api/places?query=Hai");

        Assert.Equal("""[{"name":"Haifa","region":"Haifa District, Israel","latitude":32.81,"longitude":34.99}]""", json);
        Assert.Equal("Hai", Source.LastQuery);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?query=")]
    [InlineData("?query=a")]
    [InlineData("?query=" + "01234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890")]
    public async Task PlaceSearch_ShortQuery_Is400(string query) // or too long
    {
        using var admin = _app.Admin();
        var res = await admin.GetAsync("/api/places" + query);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Null(Source.LastQuery);
    }

    [Fact]
    public async Task PlaceSearch_Failure_Is502()
    {
        Source.Failure = new WeatherException("internal detail");
        using var admin = _app.Admin();

        var res = await admin.GetAsync("/api/places?query=Haifa");

        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("The place search can't be reached.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PlaceSearch_NeedsTheAdminKey()
    {
        using var client = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/places?query=Haifa")).StatusCode);
    }
}
