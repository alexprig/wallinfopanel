using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using WallIServer.Boards;
using WallIServer.Imaging;
using WallIServer.Storage;
using WallIServer.Widgets;
using WallIServer.Widgets.Signal;

namespace WallIServer.Tests;

public class SignalScaleTests
{
    [Theory]
    [InlineData(-120, -90, -50, 0, 0)]
    [InlineData(-90, -90, -50, 0, 0)]
    [InlineData(-89, -90, -50, 1, 1)]
    [InlineData(-80, -90, -50, 1, 2)]  // exactly a quarter
    [InlineData(-61, -90, -50, 3, 4)]
    [InlineData(-50, -90, -50, 4, 5)]
    [InlineData(-10, -90, -50, 4, 5)]
    [InlineData(0, -10, 10, 2, 3)]
    [InlineData(3.9, 3.0, 4.2, 3, 4)]
    [InlineData(20, 100, 0, 4, 4)]     // turned around: lower is better
    [InlineData(100, 100, 0, 0, 0)]
    [InlineData(0, 100, 0, 4, 5)]
    [InlineData(0.3, 0, 0.5, 3, 3)]    // rounding errors don't add a bar
    public void Filled_RoundsUp(double value, double min, double max, int ofFour, int ofFive) =>
        Assert.Equal((ofFour, ofFive), (SignalScale.Filled(value, min, max, 4), SignalScale.Filled(value, min, max, 5)));
}

public sealed class SignalWidgetTests : IDisposable
{
    private const int X = 100, Y = 50;
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private static JsonObject Settings(string type = "vertical", string value = "board.signal", double min = -90, double max = -50, int foreground = 0) =>
        new() { ["type"] = type, ["value"] = value, ["min"] = min, ["max"] = max, ["foreground"] = foreground.ToString() };

    /// <summary>The levels of a board with one widget; the panel last reported this signal.</summary>
    private async Task<byte[]> DrawAsync(int? rssi, JsonObject settings, int w = 64, int h = 64, int? background = Gray2.White)
    {
        var device = new DeviceRecord { Id = "hall", Name = "Hall", TokenHash = "" };
        if (rssi is { } value) device.Latest.Rssi = new(value, _app.Time.Now);
        var board = new Board { Components = [new WidgetComponent { Widget = "signal", X = X, Y = Y, W = w, H = h, Background = background, Settings = settings }] };
        var drawn = await _app.Services.GetRequiredService<BoardService>().RenderAsync(device, board, mayWait: false, TestContext.Current.CancellationToken);
        return Gray2.Unpack(drawn.Body);
    }

    private static int Count(byte[] levels, byte level) => levels.Count(l => l == level);

    [Theory]
    [InlineData("vertical", 4)]
    [InlineData("horizontal", 5)]
    public async Task EveryStep_FillsMore(string type, int parts)
    {
        int last = 0;
        for (int step = 0; step <= parts; step++)
        {
            int black = Count(await DrawAsync(-100 + step * 10, Settings(type, min: -100, max: -100 + parts * 10)), Gray2.Black);
            Assert.True(black > last, $"step {step}: {black} black pixels after {last}");
            last = black;
        }
    }

    [Theory]
    [InlineData("vertical")]
    [InlineData("horizontal")]
    public async Task ValuesOfTheSameStep_LookTheSame(string type) =>
        Assert.Equal(await DrawAsync(-61, Settings(type)), await DrawAsync(-62, Settings(type)));

    /// <summary>Grey would make the panel flash.</summary>
    [Theory]
    [InlineData("vertical", -61)]
    [InlineData("horizontal", -61)]
    [InlineData("vertical", null)]
    [InlineData("horizontal", null)]
    public async Task BlackOnWhite_UsesNoGrey(string type, int? rssi)
    {
        var levels = await DrawAsync(rssi, Settings(type), 90, 70);
        Assert.Equal(levels.Length, Count(levels, Gray2.Black) + Count(levels, Gray2.White));
    }

    [Fact]
    public async Task Colours_AreTheChosenOnes()
    {
        var levels = await DrawAsync(-61, Settings(foreground: Gray2.LightGrey), background: Gray2.Black);
        Assert.True(Count(levels, Gray2.LightGrey) > 100);
        Assert.Equal(64 * 64, Count(levels, Gray2.LightGrey) + Count(levels, Gray2.Black));
        Assert.Equal(0, Count(levels, Gray2.DarkGrey));
    }

    [Theory]
    [InlineData("vertical")]
    [InlineData("horizontal")]
    public async Task NoValue_DiffersFromTheWeakestSignal(string type)
    {
        var missing = await DrawAsync(null, Settings(type));
        Assert.NotEqual(await DrawAsync(-100, Settings(type)), missing);
        Assert.Equal(missing, await DrawAsync(-61, Settings(type, value: "not.there")));
        Assert.Equal(missing, await DrawAsync(-61, Settings(type, value: "time"))); // not a number
    }

    [Fact]
    public async Task OtherParameters_AndDecimals_Work()
    {
        var device = new DeviceRecord { Id = "hall", Name = "Hall", TokenHash = "" };
        device.Latest.BattMv = new(3900, _app.Time.Now);
        var values = _app.Services.GetRequiredService<ParameterCatalog>().Get(_app.Time.Now, TimeZoneInfo.Utc, device);
        Assert.Equal(3.9, SignalWidget.ValueOf(values, "board.voltage"));
        Assert.Equal(65, SignalWidget.ValueOf(values, "BOARD.battery"));
        Assert.Null(SignalWidget.ValueOf(values, "board.signal"));
        Assert.Null(SignalWidget.ValueOf(values, "date"));
    }

    [Theory]
    [InlineData(Gray2.White, 0)]
    [InlineData(Gray2.Black, 3)]
    public async Task EqualLimits_ShowAMessage(int background, int foreground)
    {
        var settings = Settings(min: -50, max: -50, foreground: foreground);
        var levels = await DrawAsync(-61, settings, background: background);
        Assert.InRange(Count(levels, (byte)foreground) - (foreground == 3 ? levels.Length - 64 * 64 : 0), 20, 1000);
    }

    /// <summary>The symbol keeps its proportions and stays in the middle of the box.</summary>
    [Theory]
    [InlineData("vertical", 64, 64)]
    [InlineData("vertical", 300, 60)]
    [InlineData("vertical", 40, 200)]
    [InlineData("horizontal", 64, 64)]
    [InlineData("horizontal", 300, 60)]
    [InlineData("horizontal", 40, 200)]
    [InlineData("horizontal", 16, 16)]
    public async Task Symbol_FitsTheBox(string type, int w, int h)
    {
        var levels = await DrawAsync(-50, Settings(type), w, h);
        var used = Enumerable.Range(0, levels.Length).Where(i => levels[i] == Gray2.Black).Select(i => (X: i % Gray2.Width - X, Y: i / Gray2.Width - Y)).ToList();
        int left = used.Min(p => p.X), right = w - 1 - used.Max(p => p.X), top = used.Min(p => p.Y), bottom = h - 1 - used.Max(p => p.Y);
        Assert.True(Math.Min(Math.Min(left, right), Math.Min(top, bottom)) >= 0);
        Assert.InRange(left - right, -2, 2);
        Assert.InRange(top - bottom, -2, 2);
        double ratio = (double)(w - left - right) / (h - top - bottom);
        Assert.InRange(ratio, 1.0, 1.5);
        Assert.True(w - left - right >= w * 0.7 || h - top - bottom >= h * 0.7, "it doesn't use the box");
    }

    /// <summary>An outline is closed: white from outside doesn't get into the empty parts.</summary>
    [Theory]
    [InlineData("vertical", 64, 4)]
    [InlineData("horizontal", 64, 5)]
    [InlineData("vertical", 200, 4)]
    [InlineData("horizontal", 200, 5)]
    public async Task Outlines_HaveNoGaps(string type, int size, int parts)
    {
        var levels = await DrawAsync(-100, Settings(type), size, size);
        int areas = 0;
        for (int start = 0; start < levels.Length; start++)
        {
            if (levels[start] != Gray2.White) continue;
            areas++;
            var open = new Stack<int>([start]);
            while (open.TryPop(out int i))
            {
                if (levels[i] != Gray2.White) continue;
                levels[i] = Gray2.LightGrey; // seen
                int x = i % Gray2.Width;
                if (x > 0) open.Push(i - 1);
                if (x < Gray2.Width - 1) open.Push(i + 1);
                if (i >= Gray2.Width) open.Push(i - Gray2.Width);
                if (i < levels.Length - Gray2.Width) open.Push(i + Gray2.Width);
            }
        }
        Assert.Equal(parts + 1, areas); // and the board around them
    }

    [Theory]
    [InlineData("vertical")]
    [InlineData("horizontal")]
    public async Task SmallestBox_StillDraws(string type) =>
        Assert.True(Count(await DrawAsync(-61, Settings(type), 8, 8), Gray2.Black) > 0);

    [Theory]
    [InlineData("""{}""", HttpStatusCode.OK)]
    [InlineData("""{"value":"board.battery","min":0,"max":100.5,"type":"horizontal","foreground":"3"}""", HttpStatusCode.OK)]
    [InlineData("""{"min":"low"}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"type":"diagonal"}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"foreground":"4"}""", HttpStatusCode.BadRequest)]
    public async Task Api_ChecksTheSettings(string settings, HttpStatusCode expected)
    {
        await _app.CreateDeviceAsync("hall");
        using var admin = _app.Admin();
        var body = new StringContent($$"""{"components":[{"type":"widget","widget":"signal","w":64,"h":64,"settings":{{settings}}}]}""", Encoding.UTF8, "application/json");
        Assert.Equal(expected, (await admin.PostAsync("/api/devices/hall/board/preview", body, TestContext.Current.CancellationToken)).StatusCode);
    }

    /// <summary>The level changes from one update to the next: only then is the panel redrawn, without flashing.</summary>
    [Fact]
    public async Task Panel_IsRedrawnFast_OnlyWhenTheLevelChanges()
    {
        var token = await _app.CreateDeviceAsync("hall");
        await _app.SetBoardAsync("hall", new WidgetComponent { Widget = "signal", X = X, Y = Y, W = 64, H = 64, Background = Gray2.White, Settings = [] });

        async Task<HttpResponseMessage> PollAsync(int rssi, string? etag)
        {
            using var device = _app.Device(token);
            device.DefaultRequestHeaders.Remove("X-Rssi");
            device.DefaultRequestHeaders.Add("X-Rssi", rssi.ToString());
            if (etag is not null) device.DefaultRequestHeaders.TryAddWithoutValidation("If-None-Match", etag);
            return await device.GetAsync("/api/panel/hall", TestContext.Current.CancellationToken);
        }

        var first = await PollAsync(-61, null);
        var etag = first.Headers.ETag!.ToString();
        Assert.Equal(HttpStatusCode.NotModified, (await PollAsync(-62, etag)).StatusCode);
        var changed = await PollAsync(-85, etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("fast", changed.Headers.GetValues("X-Refresh").Single());
    }
}
