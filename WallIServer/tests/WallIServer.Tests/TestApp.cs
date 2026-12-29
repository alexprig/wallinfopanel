using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Storage;
using WallIServer.Widgets;
using WallIServer.Widgets.Calendar;
using WallIServer.Widgets.Weather;

namespace WallIServer.Tests;

/// <summary>A controllable clock.</summary>
public sealed class FakeTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Weather without the internet: answers, fails or waits as the test says.</summary>
public sealed class FakeWeatherSource(TimeProvider time) : IWeatherSource
{
    private readonly ConcurrentQueue<Place> _fetched = new();

    /// <summary>What a fetch returns, stamped with the time of the call.</summary>
    public WeatherData Answer { get; set; } = new(default, "Europe/Berlin",
        new(7.6, 3.8, 80, 3, false, 1009.4, 4.7, 270),
        [new(DateTimeOffset.UnixEpoch, 7.7, 18), new(DateTimeOffset.UnixEpoch.AddHours(1), 7.5, null)],
        [new(DateTimeOffset.UnixEpoch, 80, 9.3, 4.3, null)]);
    public IReadOnlyList<PlaceResult> Results { get; set; } = [];
    /// <summary>When set, every call fails with it.</summary>
    public WeatherException? Failure { get; set; }
    /// <summary>A fetch doesn't answer before this task of its place is done.</summary>
    public Func<Place, Task> Delay { get; set; } = _ => Task.CompletedTask;

    /// <summary>The places of all fetches, in the order of the calls.</summary>
    public IReadOnlyList<Place> Fetched => [.. _fetched];
    public int Calls => _fetched.Count;
    public string? LastQuery { get; private set; }

    public async Task<WeatherData> FetchAsync(Place place, CancellationToken ct)
    {
        var (answer, failure, at) = (Answer, Failure, time.GetUtcNow());
        _fetched.Enqueue(place);
        await Delay(place).WaitAsync(ct);
        return failure is null ? answer with { FetchedAt = at } : throw failure;
    }

    public Task<IReadOnlyList<PlaceResult>> SearchAsync(string query, CancellationToken ct)
    {
        LastQuery = query;
        return Failure is null ? Task.FromResult(Results) : Task.FromException<IReadOnlyList<PlaceResult>>(Failure);
    }
}

/// <summary>Calendars without the internet.</summary>
public sealed class FakeCalendarSource(TimeProvider time) : ICalendarSource
{
    private readonly ConcurrentQueue<string> _fetched = new();

    public IReadOnlyList<CalendarEntry> Events { get; set; } = [];
    /// <summary>Events of single links, instead of <see cref="Events"/>.</summary>
    public Dictionary<string, IReadOnlyList<CalendarEntry>> ByLink { get; set; } = [];
    /// <summary>When set, every call fails with it.</summary>
    public CalendarException? Failure { get; set; }
    public IReadOnlyList<string> Fetched => [.. _fetched];

    public Task<CalendarData> FetchAsync(string link, CancellationToken ct)
    {
        _fetched.Enqueue(link);
        return Failure is null ? Task.FromResult(new CalendarData(time.GetUtcNow(), ByLink.GetValueOrDefault(link, Events))) : Task.FromException<CalendarData>(Failure);
    }
}

/// <summary>The app on a TestServer with its own temp data directory and a fake clock.</summary>
public sealed class TestApp : WebApplicationFactory<Program>
{
    public const string AdminKey = "test-admin-key-123";

    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "walliserver-tests", Guid.NewGuid().ToString("N"));
    public FakeTime Time { get; } = new(new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero));
    public FakeWeatherSource Weather { get; }

    public FakeCalendarSource Calendar { get; }

    public TestApp() => (Weather, Calendar) = (new FakeWeatherSource(Time), new FakeCalendarSource(Time));

    /// <summary>Extra services of one test, e.g. a fake widget. Set it before the app is first used.</summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WallIServer:AdminApiKey"] = AdminKey,
            ["WallIServer:DataDirectory"] = DataDir,
        }));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Time);
            services.AddSingleton<IWeatherSource>(Weather);
            services.AddSingleton<ICalendarSource>(Calendar);
            // Tests run the refreshers themselves.
            foreach (var refresher in new[] { typeof(WeatherRefresher), typeof(CalendarRefresher) })
                services.Remove(services.Single(s => s.ServiceType == typeof(IHostedService) && s.ImplementationType == refresher));
            ConfigureServices?.Invoke(services);
        });
    }

    public DeviceStore Store => Services.GetRequiredService<DeviceStore>();

    public HttpClient Admin()
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Add("X-Api-Key", AdminKey);
        return c;
    }

    public HttpClient Device(string token)
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        c.DefaultRequestHeaders.Add("X-Fw", "0.1.0");
        c.DefaultRequestHeaders.Add("X-Batt-mV", "3900");
        c.DefaultRequestHeaders.Add("X-Rssi", "-60");
        c.DefaultRequestHeaders.Add("X-Boot", "timer");
        c.DefaultRequestHeaders.Add("X-Fast-Count", "0");
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WallISetup/0.1.0");
        return c;
    }

    /// <summary>
    /// Creates a device through the admin API and returns its token. Its board is empty, so tests
    /// start from a white panel, unless they ask for the default one.
    /// </summary>
    public async Task<string> CreateDeviceAsync(string id, object? extra = null, bool defaultBoard = false)
    {
        using var admin = Admin();
        var body = new Dictionary<string, object?> { ["id"] = id };
        if (extra is not null)
            foreach (var p in extra.GetType().GetProperties()) body[p.Name] = p.GetValue(extra);
        var res = await admin.PostAsJsonAsync("/api/devices", body);
        res.EnsureSuccessStatusCode();
        var created = await res.Content.ReadFromJsonAsync<CreatedDto>();
        if (!defaultBoard) await RemoveDefaultBoardAsync(id);
        return created!.Token;
    }

    /// <summary>As if the device had been created without a default board: no board file, no picture.</summary>
    private async Task RemoveDefaultBoardAsync(string id)
    {
        using (await Store.AcquireAsync(id))
        {
            foreach (var image in (await Store.LoadBoardAsync(id)).Components.OfType<ImageComponent>())
                Services.GetRequiredService<PictureStore>().Delete(image.PictureId);
            File.Delete(Path.Combine(DataDir, "devices", id, "board.json"));
        }
    }

    /// <summary>Saves the device's board directly, without the API.</summary>
    public async Task SetBoardAsync(string id, params BoardComponent[] components)
    {
        using (await Store.AcquireAsync(id))
            await Store.SaveBoardAsync(id, new Board { Components = components });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            try { Directory.Delete(DataDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public sealed record CreatedDto(System.Text.Json.JsonElement Device, string Token);
}

public static class TestImages
{
    /// <summary>Encodes a solid-colour PNG.</summary>
    public static byte[] SolidPng(int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        bmp.Erase(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>A horizontal black→white gradient PNG.</summary>
    public static byte[] GradientPng(int w, int h)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (int x = 0; x < w; x++)
        {
            byte v = (byte)(x * 255 / Math.Max(1, w - 1));
            for (int y = 0; y < h; y++) bmp.SetPixel(x, y, new SKColor(v, v, v));
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Body with every pixel at <paramref name="level"/>.</summary>
    public static byte[] Flat(byte level)
    {
        var levels = new byte[Gray2.PixelCount];
        Array.Fill(levels, level);
        return Gray2.Pack(levels);
    }

    /// <summary>Copy of <paramref name="levels"/> with a filled rectangle, packed.</summary>
    public static byte[] WithRect(byte[] levels, int x, int y, int w, int h, byte level)
    {
        var copy = (byte[])levels.Clone();
        for (int yy = y; yy < y + h; yy++)
            for (int xx = x; xx < x + w; xx++)
                copy[yy * Gray2.Width + xx] = level;
        return Gray2.Pack(copy);
    }
}
