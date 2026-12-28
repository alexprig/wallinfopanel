using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SkiaSharp;
using WallIServer.Storage;

namespace WallIServer.Tests;

/// <summary>Values from requests have a limited length and only allowed characters, above all those in file paths.</summary>
public class InputValidationTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly HttpClient _admin;

    public InputValidationTests() => _admin = _app.Admin();

    public void Dispose() { _admin.Dispose(); _app.Dispose(); }

    private static StringContent Json(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task AssertErrorAsync(HttpResponseMessage res, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([field], problem.GetProperty("errors").EnumerateObject().Select(p => p.Name));
    }

    public static TheoryData<string> BadIds =>
        ["a\n", "\na", "a\0", "..", "../x", "a/b", "a\\b", "a.b", "A", "ä", "a b", "%2e%2e", new string('a', 33)];

    [Theory]
    [MemberData(nameof(BadIds))]
    public async Task BadDeviceId_CreatesNothing(string id)
    {
        await AssertErrorAsync(await _admin.PostAsync("/api/devices", Json(new { id })), "id");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_app.DataDir, "devices")));
    }

    [Theory]
    [MemberData(nameof(BadIds))]
    public async Task BadDeviceId_IsRefusedInUrlsAndByTheStore(string id)
    {
        Assert.False(DeviceStore.IsValidId(id));
        await Assert.ThrowsAsync<ArgumentException>(() => _app.Store.LoadAsync(id));
        if (id is ".." or "a\0") return; // the client resolves the first, ASP.NET refuses the second itself
        var url = "/api/devices/" + Uri.EscapeDataString(id);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.DeleteAsync(url)).StatusCode);
    }

    [Theory]
    [InlineData("0123456789abcdef\n")]
    [InlineData("0123456789ABCDEF")]
    [InlineData("0123456789abcde")]
    [InlineData("../devices/a/device")]
    public void BadPictureId_NeverReachesAPath(string id)
    {
        var pictures = new PictureStore(_app.Store);
        Assert.False(PictureStore.IsValidId(id));
        Assert.False(pictures.Exists(id));
        Assert.Throws<ArgumentException>(() => pictures.Delete(id));
    }

    [Theory]
    [InlineData("name", "a\nb")]
    [InlineData("name", "a\0b")]
    [InlineData("timeZone", "../zoneinfo/Europe/Berlin")]
    [InlineData("timeZone", "/etc/hosts")]
    [InlineData("timeZone", "Europe/Berlin\n")]
    [InlineData("pendingUrl", "http://x/a\nb")]
    [InlineData("pendingUrl", "http://x/a b")]
    [InlineData("pendingUrl", "http://x/ä")]
    [InlineData("pendingUrl", "http://")]
    public async Task BadDeviceSetting_Is400(string field, string value)
    {
        await _app.CreateDeviceAsync("hall");
        await AssertErrorAsync(await _admin.PutAsync("/api/devices/hall", Json(new Dictionary<string, string> { [field] = value })), field);
    }

    [Fact]
    public async Task LongTimeZone_IsNotEchoed()
    {
        await _app.CreateDeviceAsync("hall");
        var res = await _admin.PutAsync("/api/devices/hall", Json(new { timeZone = new string('x', 5000) }));
        await AssertErrorAsync(res, "timeZone");
        Assert.True((await res.Content.ReadAsStringAsync()).Length < 1000);
    }

    [Theory]
    [InlineData("America/Argentina/Buenos_Aires")]
    [InlineData("Etc/GMT+5")]
    [InlineData("UTC")]
    public async Task UsualTimeZones_AreAccepted(string timeZone)
    {
        await _app.CreateDeviceAsync("hall");
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsync("/api/devices/hall", Json(new { timeZone }))).StatusCode);
    }

    [Theory]
    [InlineData("image", "pictureId")]
    [InlineData("widget", "widget")]
    public async Task LongBoardReference_IsNotEchoed(string type, string field)
    {
        await _app.CreateDeviceAsync("hall");
        var component = new Dictionary<string, object> { ["type"] = type, ["w"] = 40, ["h"] = 40, [field] = new string('a', 5000) };
        var res = await _admin.PutAsync("/api/devices/hall/board", Json(new { components = new[] { component } }));
        await AssertErrorAsync(res, $"components[0].{field}");
        Assert.True((await res.Content.ReadAsStringAsync()).Length < 1000);
    }

    [Fact]
    public async Task BoardText_MayHaveLineBreaks_ButNoOtherControlCharacters()
    {
        await _app.CreateDeviceAsync("hall");
        Task<HttpResponseMessage> Save(string text) => _admin.PutAsync("/api/devices/hall/board",
            Json(new { components = new[] { new { type = "text", w = 40, h = 40, text } } }));
        Assert.Equal(HttpStatusCode.OK, (await Save("a\r\n\tb")).StatusCode);
        await AssertErrorAsync(await Save("a\0b"), "components[0].text");
    }

    [Fact]
    public async Task PlaceNameAndQuery_HaveNoControlCharacters()
    {
        await AssertErrorAsync(await _admin.PutAsync("/api/widgets/weather/settings",
            Json(new { place = new { name = "a\nb", latitude = 1, longitude = 2 } })), "place");
        await AssertErrorAsync(await _admin.GetAsync("/api/places?query=a%00b"), "query");
        Assert.Null(_app.Weather.LastQuery);
    }

    [Theory]
    [InlineData("../../evil.png", "evil.png")]
    [InlineData(@"C:\photos\cat.png", "cat.png")]
    [InlineData("a\n\0b.png", "ab.png")]
    [InlineData("/", "picture")]
    public async Task PictureName_IsCleaned(string given, string stored)
    {
        var png = TestImages.SolidPng(8, 8, SKColors.Black);
        var info = await new PictureStore(_app.Store).AddAsync(png, given, _app.Time.Now);
        Assert.Equal(stored, info.Name);
    }

    [Fact]
    public async Task PictureName_IsCut_ButNotInsideACharacter()
    {
        var info = await new PictureStore(_app.Store).AddAsync(TestImages.SolidPng(8, 8, SKColors.Black),
            new string('a', 99) + "😀.png", _app.Time.Now);
        Assert.Equal(new string('a', 99), info.Name);
    }

    [Fact]
    public async Task Telemetry_KeepsOnlyPrintableAscii()
    {
        var token = await _app.CreateDeviceAsync("hall");
        using var panel = _app.Device(token);
        panel.DefaultRequestHeaders.TryAddWithoutValidation("X-Last-Error", "wifi\u0001\u00e4_" + new string('x', 100));
        await panel.GetAsync("/api/panel/hall");
        Assert.Equal("wifi_" + new string('x', 27), (await _app.Store.LoadAsync("hall"))!.Telemetry.LastError);
    }
}
