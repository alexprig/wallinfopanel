using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WallIServer.Boards;
using WallIServer.Imaging;

namespace WallIServer.Tests;

public class PanelEndpointTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private static TextComponent Box(int x, int y, int w, int h, byte level = Gray2.Black) => new() { X = x, Y = y, W = w, H = h, Background = level };

    /// <summary>One poll of a panel that shows <paramref name="etag"/>.</summary>
    private async Task<HttpResponseMessage> PollAsync(string token, string? etag, string? fastCount = "0", string? maxFast = null)
    {
        using var client = _app.Device(token);
        client.DefaultRequestHeaders.Remove("X-Fast-Count");
        if (fastCount is not null) client.DefaultRequestHeaders.TryAddWithoutValidation("X-Fast-Count", fastCount);
        if (maxFast is not null) client.DefaultRequestHeaders.TryAddWithoutValidation("X-Max-Fast", maxFast);
        if (etag is not null) client.DefaultRequestHeaders.TryAddWithoutValidation("If-None-Match", etag);
        return await client.GetAsync("/api/panel/kitchen");
    }

    private static string Tag(HttpResponseMessage res) => res.Headers.ETag!.Tag;

    private static IReadOnlyList<Gray2Region> Regions(HttpResponseMessage res) =>
        [.. Header(res, "X-Regions")!.Split(';').Select(r => r.Split(',').Select(int.Parse).ToArray()).Select(v => new Gray2Region(v[0], v[1], v[2], v[3]))];

    [Fact]
    public async Task MissingToken_Is401()
    {
        await _app.CreateDeviceAsync("kitchen");
        using var client = _app.CreateClient();
        var res = await client.GetAsync("/api/panel/kitchen");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task WrongToken_Is401()
    {
        await _app.CreateDeviceAsync("kitchen");
        using var client = _app.Device("not-the-token");
        var res = await client.GetAsync("/api/panel/kitchen");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task UnknownDevice_Is401_SameAsWrongToken()
    {
        // Device ids must not be discoverable without a valid token (protocol.md §2.2).
        await _app.CreateDeviceAsync("kitchen");
        using var client = _app.Device("x");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var wrongToken = await client.GetAsync("/api/panel/kitchen");
        var wrongTokenTime = sw.Elapsed;
        sw.Restart();
        var unknown = await client.GetAsync("/api/panel/nope");
        var unknownTime = sw.Elapsed;
        // Both rejections are padded to the same minimum duration (timing must not reveal ids).
        Assert.True(wrongTokenTime >= WallIServer.Endpoints.PanelEndpoint.MinRejectDuration - TimeSpan.FromMilliseconds(5), $"wrong token: {wrongTokenTime}");
        Assert.True(unknownTime >= WallIServer.Endpoints.PanelEndpoint.MinRejectDuration - TimeSpan.FromMilliseconds(5), $"unknown: {unknownTime}");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        // Identical apart from the per-request traceId.
        var a = await wrongToken.Content.ReadFromJsonAsync<JsonElement>();
        var b = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(a.GetProperty("title").GetString(), b.GetProperty("title").GetString());
        Assert.Equal(a.GetProperty("status").GetInt32(), b.GetProperty("status").GetInt32());
        Assert.False(b.TryGetProperty("error", out _));
        Assert.Equal(wrongToken.Headers.WwwAuthenticate.ToString(), unknown.Headers.WwwAuthenticate.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/panel/Bad_Id")).StatusCode);
    }

    [Fact]
    public async Task RejectedRequest_DoesNotBlockTheRealDevice()
    {
        // The 401 padding delay must happen outside the device lock (DoS protection).
        var token = await _app.CreateDeviceAsync("kitchen");
        using var attacker = _app.Device("wrong-token");
        using var device = _app.Device(token);
        await device.GetAsync("/api/panel/kitchen"); // warm up: the first drawing loads the fonts

        var rejected = attacker.GetAsync("/api/panel/kitchen");  // sits in its padding delay
        await Task.Delay(50);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = await device.GetAsync("/api/panel/kitchen");   // same device, same lock
        var elapsed = sw.Elapsed;

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(elapsed < TimeSpan.FromMilliseconds(150), $"real device waited {elapsed}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await rejected).StatusCode);
    }

    [Fact]
    public async Task NewDevice_GetsAWhiteFullImage_WithProtocolHeaders()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var res = await PollAsync(token, null);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("gray2", Header(res, "X-Format"));
        Assert.Equal("full", Header(res, "X-Refresh"));
        Assert.Equal("application/octet-stream", res.Content.Headers.ContentType!.MediaType);
        Assert.Equal(53_856, res.Content.Headers.ContentLength);
        Assert.Equal("900", Header(res, "X-Interval"));
        Assert.Equal("3300", Header(res, "X-Low-Batt-mV"));
        foreach (var absent in new[] { "X-Url", "X-Regions", "X-Base", "X-Next-Interval" }) Assert.Null(Header(res, absent));
        var body = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(Gray2.CreateWhiteBody(), body);
        Assert.Equal(ETag.Quote(ETag.ComputeHex(body)), Tag(res));
    }

    [Fact]
    public async Task SameBoard_Is304WithParameters()
    {
        var token = await _app.CreateDeviceAsync("kitchen", new { intervalSeconds = 1200, lowBattMv = 3500 });
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80));
        var etag = Tag(await PollAsync(token, null));
        var res = await PollAsync(token, etag);
        Assert.Equal(HttpStatusCode.NotModified, res.StatusCode);
        Assert.Equal(etag, Tag(res));
        Assert.Equal("1200", Header(res, "X-Interval"));
        Assert.Equal("3500", Header(res, "X-Low-Batt-mV"));
        Assert.Null(Header(res, "X-Refresh"));
        Assert.Empty(await res.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ClockChange_IsOneSmallFastRegion()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        await _app.SetBoardAsync("kitchen", Box(400, 0, 392, 272, Gray2.LightGrey),
            new TextComponent { X = 16, Y = 16, W = 200, H = 80, Text = "{time}", Size = 60, Smooth = false });
        var first = await PollAsync(token, null);
        var shown = await first.Content.ReadAsByteArrayAsync();
        _app.Time.Now = _app.Time.Now.AddMinutes(15);

        var res = await PollAsync(token, Tag(first));

        Assert.Equal("fast", Header(res, "X-Refresh"));
        Assert.Equal(Tag(first), Header(res, "X-Base"));
        var region = Assert.Single(Regions(res));
        Assert.True(region.X >= 16 && region.X + region.W <= 216 && region.Y >= 16 && region.Y + region.H <= 96, region.ToString());
        var body = await res.Content.ReadAsByteArrayAsync();
        Assert.True(body.Length < 2000, $"{body.Length} bytes");
        Gray2Regions.Apply(shown, [region], body);
        Assert.Equal(Tag(res), ETag.Quote(ETag.ComputeHex(shown)));
    }

    [Fact]
    public async Task DistantChanges_AreSeparateRegions_ThatRebuildTheImage()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = await PollAsync(token, null);
        var shown = await first.Content.ReadAsByteArrayAsync();
        await _app.SetBoardAsync("kitchen", Box(700, 5, 20, 10), Box(10, 200, 20, 10));

        var res = await PollAsync(token, Tag(first));

        Assert.Equal("8,200,24,10;696,5,24,10", Header(res, "X-Regions"));
        var body = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(2 * (3 * 10 + 3 * 10), body.Length);
        Gray2Regions.Apply(shown, Regions(res), body);
        Assert.Equal(Tag(res), ETag.Quote(ETag.ComputeHex(shown)));
    }

    [Fact]
    public async Task GreyChange_IsANormalRefresh()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = Tag(await PollAsync(token, null));
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80, Gray2.LightGrey));
        var res = await PollAsync(token, first);
        Assert.Equal("full", Header(res, "X-Refresh"));
        Assert.Equal("0,0,80,80", Header(res, "X-Regions"));
    }

    [Theory]
    [InlineData(Gray2.LightGrey, false)] // over 60 %: the full image
    [InlineData(Gray2.Black, true)]      // fast updates always go as regions
    public async Task LargeChange_IsFull_UnlessFast(byte level, bool regions)
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = Tag(await PollAsync(token, null));
        await _app.SetBoardAsync("kitchen", Box(0, 0, 792, 200, level));
        var res = await PollAsync(token, first);
        Assert.Equal(regions, Header(res, "X-Regions") is not null);
        Assert.Equal(regions, Header(res, "X-Base") is not null);
        Assert.Equal(regions ? 2 * 99 * 200 : 53_856, res.Content.Headers.ContentLength);
    }

    [Theory]
    [InlineData("4", "fast")]
    [InlineData("5", "full")]
    [InlineData("-1", "full")]
    [InlineData("many", "full")]
    [InlineData(null, "full")]
    public async Task FastRefresh_DependsOnThePanelsCount(string? count, string expected)
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = Tag(await PollAsync(token, null));
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80));
        var res = await PollAsync(token, first, count);
        Assert.Equal(expected, Header(res, "X-Refresh"));
        Assert.Equal("0,0,80,80", Header(res, "X-Regions"));
    }

    [Theory]
    [InlineData(null, "4", 5, "fast")]    // older firmware: the default
    [InlineData(null, "5", 5, "full")]
    [InlineData("20", "19", 20, "fast")]  // the panel's own setting
    [InlineData("20", "20", 20, "full")]
    [InlineData("0", "4", 5, "fast")]     // unusable: the default
    [InlineData("51", "5", 5, "full")]
    [InlineData("many", "5", 5, "full")]
    public async Task FastLimit_ComesFromThePanel(string? maxFast, string count, int effective, string expected)
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = Tag(await PollAsync(token, null));
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80));
        Assert.Equal(expected, Header(await PollAsync(token, first, count, maxFast), "X-Refresh"));
        Assert.Equal(effective, (await DeviceAsync()).GetProperty("effectiveMaxFastRefreshes").GetInt32());
    }

    [Theory]
    [InlineData(2, "2", "full")]
    [InlineData(30, "29", "fast")]
    public async Task FastLimit_OfTheAdmin_Wins(int limit, string count, string expected)
    {
        var token = await _app.CreateDeviceAsync("kitchen", new { maxFastRefreshes = limit });
        var first = Tag(await PollAsync(token, null));
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80));
        Assert.Equal(expected, Header(await PollAsync(token, first, count, "10"), "X-Refresh"));
        Assert.Equal(limit, (await DeviceAsync()).GetProperty("effectiveMaxFastRefreshes").GetInt32());
    }

    [Theory]
    [InlineData(Gray2.Black, "0", null)]
    [InlineData(Gray2.Black, "5", "limit")]
    [InlineData(Gray2.Black, null, "no_count")]
    [InlineData(Gray2.LightGrey, "5", "grey")] // would be full at any count
    public async Task Telemetry_SaysWhyTheRefreshIsFull(byte level, string? count, string? reason)
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = Tag(await PollAsync(token, null));
        Assert.Equal("no_image", await ReasonAsync());
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80, level));
        var second = Tag(await PollAsync(token, first, count));
        Assert.Equal(reason, await ReasonAsync());
        await PollAsync(token, second, "0");
        Assert.Null(await ReasonAsync()); // nothing changed

        async Task<string?> ReasonAsync() => (await DeviceAsync()).GetProperty("telemetry").GetProperty("fullReason").GetString();
    }

    private async Task<JsonElement> DeviceAsync()
    {
        using var admin = _app.Admin();
        return await admin.GetFromJsonAsync<JsonElement>("/api/devices/kitchen");
    }

    [Fact]
    public async Task FourIdlePolls_AfterAFastRefresh_CleanUpOnce()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var etag = Tag(await PollAsync(token, null));
        for (int i = 0; i < 6; i++) Assert.Null(Header(await PollAsync(token, etag), "X-Refresh")); // nothing to clean

        for (int i = 0; i < 3; i++) Assert.Null(Header(await PollAsync(token, etag, "1"), "X-Refresh"));
        var cleanup = await PollAsync(token, etag, "1");
        Assert.Equal(HttpStatusCode.NotModified, cleanup.StatusCode);
        Assert.Equal("full", Header(cleanup, "X-Refresh"));
        Assert.Null(Header(await PollAsync(token, etag, "0"), "X-Refresh"));
    }

    [Fact]
    public async Task UnknownETag_SendsFullImage()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var res = await PollAsync(token, "\"0123456789abcdef\"");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Null(Header(res, "X-Regions"));
        Assert.Equal(53_856, res.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task OldVersionsArePruned_ButTheShownOneStillWorksForThisPoll()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var first = Tag(await PollAsync(token, null));
        for (int i = 0; i < 8; i++)
        {
            // The panel fails to store each update and keeps asking with its first image.
            await _app.SetBoardAsync("kitchen", Box(i * 80, 0, 8, 8));
            Assert.NotNull(Header(await PollAsync(token, first), "X-Regions"));
        }
        await _app.SetBoardAsync("kitchen", Box(0, 80, 8, 8));
        var res = await PollAsync(token, first);
        Assert.Null(Header(res, "X-Regions"));
        Assert.Equal(53_856, res.Content.Headers.ContentLength);
        Assert.Equal(8, Directory.GetFiles(Path.Combine(_app.DataDir, "devices", "kitchen", "versions"), "*.g2").Length);
    }

    [Fact]
    public async Task MissingPicture_DoesNotStopUpdates()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        await _app.SetBoardAsync("kitchen", new ImageComponent { X = 0, Y = 0, W = 80, H = 80, PictureId = "0123456789abcdef" });
        Assert.Equal(HttpStatusCode.OK, (await PollAsync(token, null)).StatusCode);
    }

    [Fact]
    public async Task RequestedNextInterval_IsSentOnce()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        using var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/devices/kitchen", new { nextIntervalSeconds = 60 })).StatusCode);
        (await admin.PutAsJsonAsync("/api/devices/kitchen", new { nextIntervalSeconds = 240 })).EnsureSuccessStatusCode();
        var res = await PollAsync(token, null);
        Assert.Equal("240", Header(res, "X-Next-Interval"));
        Assert.Equal("900", Header(res, "X-Interval"));
        // A retry in the same wake (regions didn't fit) must get it too.
        Assert.Equal("240", Header(await PollAsync(token, null), "X-Next-Interval"));
        _app.Time.Now = _app.Time.Now.AddSeconds(240);
        Assert.Null(Header(await PollAsync(token, null), "X-Next-Interval"));

        (await admin.PutAsJsonAsync("/api/devices/kitchen", new { nextIntervalSeconds = 240 })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync("/api/devices/kitchen", new { nextIntervalSeconds = 0 })).EnsureSuccessStatusCode();
        Assert.Null(Header(await PollAsync(token, null), "X-Next-Interval"));
    }

    [Fact]
    public async Task RequestedNextInterval_IsSentAgain_WhenThePanelReportsAFailure()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        using var admin = _app.Admin();
        (await admin.PutAsJsonAsync("/api/devices/kitchen", new { nextIntervalSeconds = 3600 })).EnsureSuccessStatusCode();
        await PollAsync(token, null);
        _app.Time.Now = _app.Time.Now.AddSeconds(300);
        using var client = _app.Device(token);
        client.DefaultRequestHeaders.Add("X-Last-Error", "bad_response");
        Assert.Equal("3600", Header(await client.GetAsync("/api/panel/kitchen"), "X-Next-Interval"));
    }

    [Fact]
    public async Task DamagedStorage_DoesNotStopUpdates()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var empty = Tag(await PollAsync(token, null)); // also creates the folders
        await _app.SetBoardAsync("kitchen", Box(0, 0, 80, 80), new ImageComponent { X = 80, W = 80, H = 80, PictureId = "0123456789abcdef" });
        Directory.Delete(Path.Combine(_app.DataDir, "pictures"), recursive: true);
        var first = await PollAsync(token, null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotEqual(empty, Tag(first)); // the rest of the board is drawn

        // An unreadable board keeps the last picture on the panel.
        await File.WriteAllTextAsync(Path.Combine(_app.DataDir, "devices", "kitchen", "board.json"), "{ broken");
        Assert.Equal(HttpStatusCode.NotModified, (await PollAsync(token, Tag(first))).StatusCode);
        Assert.Equal(53_856, (await PollAsync(token, null)).Content.Headers.ContentLength);
    }

    [Fact]
    public async Task TruncatedVersionFile_IsRepaired()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var etag = Tag(await PollAsync(token, null));
        await File.WriteAllBytesAsync(Path.Combine(_app.DataDir, "devices", "kitchen", "versions", etag.Trim('"') + ".g2"), [1, 2, 3]);
        Assert.Equal(HttpStatusCode.OK, (await PollAsync(token, etag)).StatusCode);
        Assert.Equal(HttpStatusCode.NotModified, (await PollAsync(token, etag)).StatusCode);
    }

    [Fact]
    public async Task ImageUpdatedAt_ChangesOnlyWithTheImage()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        var drawn = _app.Time.Now;
        var etag = Tag(await PollAsync(token, null));
        _app.Time.Now = drawn.AddHours(5);
        await PollAsync(token, etag);
        using var admin = _app.Admin();
        var device = await admin.GetFromJsonAsync<JsonElement>("/api/devices/kitchen");
        Assert.Equal(drawn, device.GetProperty("imageUpdatedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task ShownDate_WakesThePanelJustAfterMidnight()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        _app.Time.Now = new DateTimeOffset(2026, 11, 21, 23, 50, 0, TimeSpan.Zero);
        Assert.Null(Header(await PollAsync(token, null), "X-Next-Interval"));
        await _app.SetBoardAsync("kitchen", new TextComponent { W = 200, H = 40, Text = "{date}" });
        Assert.Equal("660", Header(await PollAsync(token, null), "X-Next-Interval"));
    }

    [Fact]
    public async Task Telemetry_IsRecorded()
    {
        var token = await _app.CreateDeviceAsync("kitchen");
        _app.Time.Now = new DateTimeOffset(2026, 11, 21, 8, 30, 0, TimeSpan.Zero);
        using var client = _app.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/panel/kitchen");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        req.Headers.TryAddWithoutValidation("X-Fw", "0.1.2");
        req.Headers.TryAddWithoutValidation("X-Batt-mV", "3712");
        req.Headers.TryAddWithoutValidation("X-Rssi", "-67");
        req.Headers.TryAddWithoutValidation("X-Fast-Count", "3");
        req.Headers.TryAddWithoutValidation("X-Boot", "init");
        req.Headers.TryAddWithoutValidation("X-Last-Error", "wifi_auth");
        req.Headers.TryAddWithoutValidation("User-Agent", "WallISetup/0.1.2");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(req)).StatusCode);

        using var admin = _app.Admin();
        var dev = await admin.GetFromJsonAsync<JsonElement>("/api/devices/kitchen");
        var t = dev.GetProperty("telemetry");
        Assert.Equal("0.1.2", t.GetProperty("firmware").GetString());
        Assert.Equal(3712, t.GetProperty("battMv").GetInt32());
        Assert.Equal(-67, t.GetProperty("rssi").GetInt32());
        Assert.Equal(3, t.GetProperty("fastCount").GetInt32());
        Assert.Equal("init", t.GetProperty("boot").GetString());
        Assert.Equal("wifi_auth", t.GetProperty("lastError").GetString());
        Assert.Equal("WallISetup/0.1.2", t.GetProperty("userAgent").GetString());
        Assert.Equal("full", t.GetProperty("lastResponse").GetString());
        Assert.Equal(_app.Time.Now, t.GetProperty("lastSeen").GetDateTimeOffset());
    }

    [Fact]
    public async Task Telemetry_RecordsTheIntervalTheServerSent()
    {
        // The admin page needs this to avoid flagging a panel in its night pause as overdue.
        var token = await _app.CreateDeviceAsync("kitchen", new { nightStart = "22:00", nightEnd = "07:00", timeZone = "UTC" });
        _app.Time.Now = new DateTimeOffset(2026, 11, 21, 23, 0, 0, TimeSpan.Zero); // inside the night window
        using var device = _app.Device(token);
        var res = await device.GetAsync("/api/panel/kitchen");
        var sent = int.Parse(res.Headers.GetValues("X-Next-Interval").Single());
        Assert.Equal(8 * 3600, sent); // until 07:00

        using var admin = _app.Admin();
        var dev = await admin.GetFromJsonAsync<JsonElement>("/api/devices/kitchen");
        Assert.Equal(sent, dev.GetProperty("telemetry").GetProperty("lastIntervalSeconds").GetInt32());
    }

    [Fact]
    public async Task NightWindow_IsAppliedInDeviceTimeZone()
    {
        var token = await _app.CreateDeviceAsync("kitchen", new { nightStart = "22:00", nightEnd = "06:00", timeZone = "Europe/Berlin" });
        _app.Time.Now = new DateTimeOffset(2026, 1, 15, 20, 50, 0, TimeSpan.Zero); // 21:50 in Berlin
        using var client = _app.Device(token);
        var res = await client.GetAsync("/api/panel/kitchen");
        Assert.Equal((8 * 3600 + 600).ToString(), Header(res, "X-Next-Interval"));
    }

    [Fact]
    public async Task PendingUrl_IsSentAsXUrl()
    {
        var token = await _app.CreateDeviceAsync("kitchen", new { pendingUrl = "http://10.0.0.5:5080/api/panel/kitchen" });
        using var client = _app.Device(token);
        var res = await client.GetAsync("/api/panel/kitchen");
        Assert.Equal("http://10.0.0.5:5080/api/panel/kitchen", Header(res, "X-Url"));
    }

    private static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() :
        res.Content.Headers.TryGetValues(name, out var c) ? c.FirstOrDefault() : null;
}
