using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WallIServer.Boards;
using WallIServer.Storage;

namespace WallIServer.Tests;

/// <summary>What the panel reports about itself: stored, kept as history, shown on boards.</summary>
public class BoardParameterTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    private string HistoryDir => Path.Combine(_app.DataDir, "devices", "hall", "history");

    /// <summary>One request with the usual headers; <paramref name="headers"/> replaces some, null removes one.</summary>
    private async Task<HttpResponseMessage> PollAsync(string token, params (string Name, string? Value)[] headers)
    {
        using var client = _app.Device(token);
        (string, string?)[] usual = [("X-Name", "wallpanel-3fa2"), ("X-Ip", "192.168.1.42"), ("X-Ssid", "Home")];
        foreach (var (name, value) in usual.Concat(headers))
        {
            client.DefaultRequestHeaders.Remove(name);
            if (value is not null) client.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
        }
        return await client.GetAsync("/api/panel/hall");
    }

    private async Task<Dictionary<string, string>> ValuesAsync()
    {
        using var admin = _app.Admin();
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/parameters?device=hall");
        return list.EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("value").GetString()!);
    }

    private async Task<JsonElement[]> HistoryAsync(string query = "")
    {
        using var admin = _app.Admin();
        return [.. (await admin.GetFromJsonAsync<JsonElement>($"/api/devices/hall/history{query}")).EnumerateArray()];
    }

    private static ReportedValues Parse(string name, string value) =>
        ReportedValues.Parse(new HeaderDictionary { [name] = value });

    // ------------------------------------------------------------------ reading the headers

    [Theory]
    [InlineData("Home", "Home")]
    [InlineData("K%C3%BCche%20%2B1", "Küche +1")]
    [InlineData("100%25", "100%")]
    [InlineData("a+b", "a+b")]
    [InlineData("%F0%9F%8F%A0", "🏠")]
    [InlineData("%FF%FE", null)]      // not UTF-8
    [InlineData("a%0Ab", null)]       // line break
    [InlineData("a%", null)]
    [InlineData("a%4", null)]
    [InlineData("a%zz", null)]
    [InlineData("a%+1", null)]
    [InlineData("", null)]
    [InlineData("%20", null)]
    [InlineData("12345678901234567890123456789012", "12345678901234567890123456789012")]
    [InlineData("123456789012345678901234567890123", null)]
    public void NamesAreDecoded_AndUnusableOnesMissing(string header, string? expected)
    {
        Assert.Equal(expected, Parse("X-Name", header).Name);
        Assert.Equal(expected, Parse("X-Ssid", header).Ssid);
    }

    [Theory]
    [InlineData("192.168.1.42", "192.168.1.42")]
    [InlineData("192.168.1", null)]
    [InlineData("1", null)]
    [InlineData("::1", null)]
    [InlineData("0.0.0.0", null)]
    [InlineData("home", null)]
    public void OnlyIpv4AddressesCount(string header, string? expected) => Assert.Equal(expected, Parse("X-Ip", header).Ip);

    [Theory]
    [InlineData("X-Batt-mV", "3900", 3900)]
    [InlineData("X-Batt-mV", "999", null)]  // no battery wired
    [InlineData("X-Batt-mV", "15001", null)]
    [InlineData("X-Batt-mV", "full", null)]
    [InlineData("X-Rssi", "-61", -61)]
    [InlineData("X-Rssi", "31", null)]      // the ESP8266's "no value"
    [InlineData("X-Rssi", "0", null)]
    [InlineData("X-Rssi", "-121", null)]
    public void NumbersOutsideTheirRangeAreMissing(string header, string value, int? expected)
    {
        var values = Parse(header, value);
        Assert.Equal(expected, header == "X-Rssi" ? values.Rssi : values.BattMv);
    }

    [Theory]
    [InlineData(4300, 100)]
    [InlineData(4200, 100)]
    [InlineData(3920, 70)]
    [InlineData(3820, 50)]
    [InlineData(3000, 0)]
    [InlineData(2500, 0)]
    public void BatteryPercentage_FollowsALiIonCell(int mv, int percent) => Assert.Equal(percent, Battery.Percent(mv));

    [Fact]
    public void BatteryPercentage_NeverRisesWhileTheVoltageFalls_AndHasStepsOf5()
    {
        var all = Enumerable.Range(2900, 1400).Select(Battery.Percent).ToArray();
        Assert.Equal(all.Order(), all);
        Assert.All(all, p => Assert.Equal(0, p % 5));
    }

    // ------------------------------------------------------------------ latest values

    [Fact]
    public async Task EachValueKeepsTheTimeOfItsRequest()
    {
        var token = await _app.CreateDeviceAsync("hall");
        var first = _app.Time.Now;
        await PollAsync(token);
        _app.Time.Now = first.AddMinutes(15);
        await PollAsync(token, ("X-Rssi", "-70"), ("X-Ssid", null), ("X-Ip", "nonsense"));

        var latest = (await _app.Store.LoadAsync("hall"))!.Latest;
        Assert.Equal(new Reported<int>(-70, first.AddMinutes(15)), latest.Rssi);
        Assert.Equal(new Reported<string>("wallpanel-3fa2", first.AddMinutes(15)), latest.Name);
        Assert.Equal(new Reported<string>("Home", first), latest.Ssid);
        Assert.Equal(new Reported<string>("192.168.1.42", first), latest.Ip);
    }

    [Fact]
    public async Task OlderFirmware_StillUpdates()
    {
        var token = await _app.CreateDeviceAsync("hall");
        Assert.Equal(HttpStatusCode.OK, (await PollAsync(token, ("X-Name", null), ("X-Ip", null), ("X-Ssid", null))).StatusCode);
        var values = await ValuesAsync();
        Assert.Equal("—", values["board.name"]);
        Assert.Equal("-60 dBm", values["board.signal"]);
    }

    // ------------------------------------------------------------------ history

    [Fact]
    public async Task History_HoldsEveryRequest_OldestFirst()
    {
        var token = await _app.CreateDeviceAsync("hall");
        var first = _app.Time.Now;
        await PollAsync(token);
        _app.Time.Now = first.AddHours(13); // the next UTC day
        await PollAsync(token, ("X-Rssi", "-70"), ("X-Batt-mV", "0"));

        var history = await HistoryAsync();
        Assert.Equal(2, history.Length);
        Assert.Equal(first, history[0].GetProperty("time").GetDateTimeOffset());
        Assert.Equal("wallpanel-3fa2", history[0].GetProperty("name").GetString());
        Assert.Equal(3900, history[0].GetProperty("battMv").GetInt32());
        Assert.Equal(65, history[0].GetProperty("battery").GetInt32());
        Assert.Equal(900, history[0].GetProperty("sleepSeconds").GetInt32());
        Assert.Equal(-70, history[1].GetProperty("rssi").GetInt32());
        Assert.Equal(JsonValueKind.Null, history[1].GetProperty("battery").ValueKind);
        Assert.Equal(2, Directory.GetFiles(HistoryDir).Length);
    }

    [Fact]
    public async Task History_IsLimitedToTheDaysAsked_AndDeletedAfter30()
    {
        var token = await _app.CreateDeviceAsync("hall");
        var first = _app.Time.Now;
        foreach (var day in new[] { 0, 25, 30, 31 })
        {
            _app.Time.Now = first.AddDays(day);
            await PollAsync(token);
        }
        Assert.Single(await HistoryAsync("?days=1"), e => e.GetProperty("time").GetDateTimeOffset() == first.AddDays(31));
        Assert.Equal(3, (await HistoryAsync("?days=30")).Length);
        Assert.Equal(3, Directory.GetFiles(HistoryDir).Length);
    }

    [Fact]
    public async Task History_LosesOnlyADamagedLine()
    {
        var token = await _app.CreateDeviceAsync("hall");
        await PollAsync(token);
        await File.AppendAllTextAsync(Directory.GetFiles(HistoryDir).Single(), "\n{\"time\":\"2026-11-2"); // power loss
        await PollAsync(token);
        Assert.Equal(2, (await HistoryAsync()).Length);
    }

    [Fact]
    public async Task History_ThatCantBeWritten_DoesntStopTheUpdate()
    {
        var token = await _app.CreateDeviceAsync("hall");
        await File.WriteAllTextAsync(HistoryDir, "a file where the folder should be");
        Assert.Equal(HttpStatusCode.OK, (await PollAsync(token)).StatusCode);
        Assert.Equal("Home", (await ValuesAsync())["board.wifi"]);
    }

    [Fact]
    public async Task History_IgnoresRejectedRequests_AndGoesWithTheDevice()
    {
        var token = await _app.CreateDeviceAsync("hall");
        Assert.Equal(HttpStatusCode.Unauthorized, (await PollAsync("wrong")).StatusCode);
        Assert.Empty(await HistoryAsync());
        await PollAsync(token);
        using var admin = _app.Admin();
        await admin.DeleteAsync("/api/devices/hall");
        Assert.False(Directory.Exists(HistoryDir));
    }

    [Theory]
    [InlineData("hall/history?days=0", HttpStatusCode.BadRequest)]
    [InlineData("hall/history?days=31", HttpStatusCode.BadRequest)]
    [InlineData("hall/history?days=30", HttpStatusCode.OK)]
    [InlineData("ghost/history", HttpStatusCode.NotFound)]
    public async Task History_ChecksItsQuery(string path, HttpStatusCode expected)
    {
        await _app.CreateDeviceAsync("hall");
        using var admin = _app.Admin();
        Assert.Equal(expected, (await admin.GetAsync($"/api/devices/{path}")).StatusCode);
        using var anyone = _app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anyone.GetAsync($"/api/devices/{path}")).StatusCode);
    }

    // ------------------------------------------------------------------ on boards

    [Fact]
    public async Task Parameters_ShowTheLatestValues()
    {
        var token = await _app.CreateDeviceAsync("hall", new { timeZone = "Europe/Warsaw" });
        Assert.All((await ValuesAsync()).Where(v => v.Key.StartsWith("board.")), v => Assert.Equal("—", v.Value));

        await PollAsync(token, ("X-Batt-mV", "3920"), ("X-Rssi", "-61"), ("X-Fw", "0.3.0"));
        var values = await ValuesAsync();
        Assert.Equal("wallpanel-3fa2", values["board.name"]);
        Assert.Equal("70%", values["board.battery"]);
        Assert.Equal("3.92 V", values["board.voltage"]);
        Assert.Equal("192.168.1.42", values["board.ip"]);
        Assert.Equal("Home", values["board.wifi"]);
        Assert.Equal("-61 dBm", values["board.signal"]);
        Assert.Equal("0.3.0", values["board.firmware"]);
        Assert.Equal("21.11. 13:00", values["board.updated"]);
    }

    [Fact]
    public async Task Parameters_WithoutADevice_AreOnlyTheClock()
    {
        using var admin = _app.Admin();
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/parameters");
        Assert.Equal(["time", "date"], list.EnumerateArray().Select(p => p.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task TheImage_ShowsTheValuesOfItsOwnRequest()
    {
        var token = await _app.CreateDeviceAsync("hall");
        await _app.SetBoardAsync("hall", new TextComponent { W = 400, H = 80, Text = "{board.signal}", Size = 40 });
        var weak = await PollAsync(token, ("X-Rssi", "-80"));
        var strong = await PollAsync(token, ("X-Rssi", "-50"));
        var weakAgain = await PollAsync(token, ("X-Rssi", "-80"));
        Assert.NotEqual(weak.Headers.ETag, strong.Headers.ETag);
        Assert.Equal(weak.Headers.ETag, weakAgain.Headers.ETag);
        Assert.False(strong.Headers.Contains("X-Next-Interval")); // no early wake
    }

    private IReadOnlyDictionary<string, Parameter> Catalog(ReportedValues values)
    {
        var device = new DeviceRecord { Id = "hall", Name = "Hall", TokenHash = "" };
        device.Latest.Update(values, _app.Time.Now);
        return _app.Services.GetRequiredService<ParameterCatalog>().Get(_app.Time.Now, TimeZoneInfo.Utc, device);
    }

    [Theory]
    [InlineData("{Board.Name}", "{time}")]             // shown as it is, not filled in again
    [InlineData("{board.name:upper}", "{time}")]       // texts have no formats
    [InlineData("{board.signal:0}", "-61")]
    [InlineData("{board.signal:D99999999}", "—")]      // would fill the memory
    [InlineData("{board.voltage:F1}", "3.9")]
    [InlineData("{board.ip}", "—")]
    [InlineData("{board.none}", "—")]
    public void Placeholders_WithBoardParameters(string text, string expected) =>
        Assert.Equal(expected, Placeholders.Fill(text, Catalog(new ReportedValues { Name = "{time}", Rssi = -61, BattMv = 3920 })));

    [Fact]
    public void NoBoardParameterWakesThePanel() =>
        Assert.All(Catalog(new ReportedValues { Name = "x" }).Values.Where(p => p.Name.StartsWith("board.")), p => Assert.Null(p.NextChange));
}
