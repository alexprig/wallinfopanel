using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using WallIServer.Storage;

namespace WallIServer.Tests;

/// <summary>What a device shows before anyone has made a board for it.</summary>
public class DefaultBoardTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly HttpClient _admin;

    public DefaultBoardTests() => _admin = _app.Admin();

    public void Dispose()
    {
        _admin.Dispose();
        _app.Dispose();
    }

    private async Task<JsonElement> ComponentsAsync(string id) =>
        (await _admin.GetFromJsonAsync<JsonElement>($"/api/devices/{id}/board")).GetProperty("components");

    private async Task<bool> IsWhiteAsync(string id)
    {
        using var bmp = SKBitmap.Decode(await _admin.GetByteArrayAsync($"/api/devices/{id}/board.png"));
        return bmp.Pixels.All(p => p == SKColors.White);
    }

    [Fact]
    public async Task ANewDevice_ShowsThePicture_OnTheWholePanel()
    {
        await _app.CreateDeviceAsync("hall", defaultBoard: true);

        var c = Assert.Single((await ComponentsAsync("hall")).EnumerateArray());
        Assert.Equal("image", c.GetProperty("type").GetString());
        Assert.Equal((0, 0, 792, 272), (c.GetProperty("x").GetInt32(), c.GetProperty("y").GetInt32(),
            c.GetProperty("w").GetInt32(), c.GetProperty("h").GetInt32()));
        Assert.Equal("contain", c.GetProperty("fit").GetString());
        Assert.False(c.GetProperty("dither").GetBoolean());
        Assert.False(await IsWhiteAsync("hall"));
    }

    [Fact]
    public async Task AllNewDevices_ShareOnePicture()
    {
        await _app.CreateDeviceAsync("hall", defaultBoard: true);
        await _app.CreateDeviceAsync("kitchen", defaultBoard: true);

        var picture = Assert.Single((await _admin.GetFromJsonAsync<JsonElement>("/api/pictures")).EnumerateArray());
        foreach (var id in new[] { "hall", "kitchen" })
            Assert.Equal(picture.GetProperty("id").GetString(), (await ComponentsAsync(id))[0].GetProperty("pictureId").GetString());
    }

    [Fact]
    public async Task ADeviceFromBefore_WithoutABoard_StaysWhite()
    {
        await _app.CreateDeviceAsync("hall", defaultBoard: true);
        File.Delete(Path.Combine(_app.DataDir, "devices", "hall", "board.json"));

        Assert.Empty((await ComponentsAsync("hall")).EnumerateArray());
        Assert.True(await IsWhiteAsync("hall"));
    }

    [Fact]
    public async Task ABoardSavedEmpty_StaysEmpty()
    {
        await _app.CreateDeviceAsync("hall", defaultBoard: true);
        (await _admin.PutAsJsonAsync("/api/devices/hall/board", new { components = Array.Empty<object>() })).EnsureSuccessStatusCode();
        (await _admin.PutAsJsonAsync("/api/devices/hall", new { name = "Hall" })).EnsureSuccessStatusCode();

        Assert.Empty((await ComponentsAsync("hall")).EnumerateArray());
    }

    [Fact]
    public async Task WhenThePictureCantBeStored_TheDeviceIsStillCreated()
    {
        _app.Services.GetRequiredService<PictureStore>(); // creates the folder
        var pictures = Path.Combine(_app.DataDir, "pictures");
        Directory.Delete(pictures, recursive: true);
        await File.WriteAllTextAsync(pictures, "in the way");

        var res = await _admin.PostAsJsonAsync("/api/devices", new { id = "hall" });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Empty((await ComponentsAsync("hall")).EnumerateArray());
    }
}
