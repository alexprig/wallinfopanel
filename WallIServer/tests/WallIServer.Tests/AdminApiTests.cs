using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SkiaSharp;
using WallIServer.Imaging;
using WallIServer.Security;

namespace WallIServer.Tests;

public class AdminApiTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task ApiKey_IsRequired()
    {
        using var anon = _app.CreateClient();
        var res = await anon.GetAsync("/api/devices");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType!.MediaType);

        using var wrong = _app.CreateClient();
        wrong.DefaultRequestHeaders.Add("X-Api-Key", "wrong-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.PostAsJsonAsync("/api/devices", new { id = "x" })).StatusCode);

        using var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/devices")).StatusCode);
    }

    [Fact]
    public async Task Create_ReturnsTokenOnce_AndStoresOnlyItsHash()
    {
        using var admin = _app.Admin();
        var res = await admin.PostAsJsonAsync("/api/devices", new { id = "livingroom", name = "Living room", timeZone = "Europe/Berlin" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal("/api/devices/livingroom", res.Headers.Location!.OriginalString);
        var created = await res.Content.ReadFromJsonAsync<JsonElement>();
        var token = created.GetProperty("token").GetString()!;
        Assert.InRange(token.Length, 1, 64);
        Assert.Equal("livingroom", created.GetProperty("device").GetProperty("id").GetString());
        Assert.Equal(900, created.GetProperty("device").GetProperty("intervalSeconds").GetInt32());

        var getText = await admin.GetStringAsync("/api/devices/livingroom");
        Assert.DoesNotContain(token, getText);
        Assert.DoesNotContain("token", getText, StringComparison.OrdinalIgnoreCase);
        var listText = await admin.GetStringAsync("/api/devices");
        Assert.DoesNotContain(token, listText);
        Assert.Contains("livingroom", listText);

        var json = await File.ReadAllTextAsync(Path.Combine(_app.DataDir, "devices", "livingroom", "device.json"));
        Assert.DoesNotContain(token, json);
        Assert.Contains(Tokens.Hash(token), json);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/devices", new { id = "livingroom" })).StatusCode);
    }

    [Theory]
    [InlineData("{\"id\":\"Bad_Id\"}", "id")]
    [InlineData("{}", "id")]
    [InlineData("{\"id\":\"a\",\"intervalSeconds\":100}", "intervalSeconds")]
    [InlineData("{\"id\":\"a\",\"intervalSeconds\":90000}", "intervalSeconds")]
    [InlineData("{\"id\":\"a\",\"lowBattMv\":2000}", "lowBattMv")]
    [InlineData("{\"id\":\"a\",\"maxFastRefreshes\":-1}", "maxFastRefreshes")]
    [InlineData("{\"id\":\"a\",\"maxFastRefreshes\":51}", "maxFastRefreshes")]
    [InlineData("{\"id\":\"a\",\"timeZone\":\"Mars/Olympus\"}", "timeZone")]
    [InlineData("{\"id\":\"a\",\"nightStart\":\"25:00\",\"nightEnd\":\"06:00\"}", "nightStart")]
    [InlineData("{\"id\":\"a\",\"nightStart\":\"22:00\"}", "nightEnd")]
    [InlineData("{\"id\":\"a\",\"pendingUrl\":\"https://x/y\"}", "pendingUrl")]
    public async Task Create_ValidatesInput(string body, string field)
    {
        using var admin = _app.Admin();
        var res = await admin.PostAsync("/api/devices", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType!.MediaType);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"expected an error for {field}: {problem}");
    }

    [Fact]
    public async Task Update_ChangesFields_AndEmptyStringClearsNight()
    {
        await _app.CreateDeviceAsync("hall", new { nightStart = "22:00", nightEnd = "06:00" });
        using var admin = _app.Admin();
        var res = await admin.PutAsJsonAsync("/api/devices/hall", new { name = "Hall", intervalSeconds = 1800, nightStart = "", nightEnd = "" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var d = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Hall", d.GetProperty("name").GetString());
        Assert.Equal(1800, d.GetProperty("intervalSeconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, d.GetProperty("nightStart").ValueKind);
        Assert.Equal("UTC", d.GetProperty("timeZone").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/devices/hall", new { intervalSeconds = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/devices/nobody", new { name = "x" })).StatusCode);
    }

    [Fact]
    public async Task MaxFastRefreshes_IsKept_AndZeroRemovesIt()
    {
        await _app.CreateDeviceAsync("hall", new { maxFastRefreshes = 12 });
        using var admin = _app.Admin();
        Assert.Equal(12, (await PutAsync(new { name = "Hall" })).GetInt32()); // omitted: kept
        Assert.Equal(JsonValueKind.Null, (await PutAsync(new { maxFastRefreshes = 0 })).ValueKind);

        async Task<JsonElement> PutAsync(object body)
        {
            var res = await admin.PutAsJsonAsync("/api/devices/hall", body);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("maxFastRefreshes");
        }
    }

    [Fact]
    public async Task RotateToken_InvalidatesOldToken()
    {
        var oldToken = await _app.CreateDeviceAsync("hall");
        using var admin = _app.Admin();
        var res = await admin.PostAsync("/api/devices/hall/token", null);
        var newToken = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Assert.NotEqual(oldToken, newToken);

        using var oldClient = _app.Device(oldToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldClient.GetAsync("/api/panel/hall")).StatusCode);
        using var newClient = _app.Device(newToken);
        Assert.Equal(HttpStatusCode.OK, (await newClient.GetAsync("/api/panel/hall")).StatusCode);
    }

    [Fact]
    public async Task Delete_RemovesDevice()
    {
        await _app.CreateDeviceAsync("hall");
        using var admin = _app.Admin();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/devices/hall")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/devices/hall")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/devices/hall")).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(_app.DataDir, "devices", "hall")));
    }
}
