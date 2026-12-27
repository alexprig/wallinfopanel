using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace WallIServer.Tests;

public class BoardApiTests : IDisposable
{
    private readonly TestApp _app = new();
    private readonly HttpClient _admin;

    public BoardApiTests() => _admin = _app.Admin();

    public void Dispose() { _admin.Dispose(); _app.Dispose(); }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static MultipartFormDataContent FileForm(byte[] bytes, string name) => new() { { new ByteArrayContent(bytes), "file", name } };

    private async Task<string> UploadAsync(byte[] png)
    {
        var res = await _admin.PostAsync("/api/pictures", FileForm(png, "photo.png"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static async Task<string[]> ErrorKeys(HttpResponseMessage res)
    {
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<JsonElement>();
        return [.. problem.GetProperty("errors").EnumerateObject().Select(p => p.Name)];
    }

    [Fact]
    public async Task Board_StartsEmpty_AndIsSaved()
    {
        await _app.CreateDeviceAsync("hall");
        var empty = await _admin.GetFromJsonAsync<JsonElement>("/api/devices/hall/board");
        Assert.Equal(0, empty.GetProperty("components").GetArrayLength());

        // "type" last, defaults left out, background none.
        var res = await _admin.PutAsync("/api/devices/hall/board", Json(
            """{"components":[{"x":8,"y":8,"w":200,"h":40,"text":"{time}","align":"center","background":null,"type":"text"}]}"""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var c = (await _admin.GetFromJsonAsync<JsonElement>("/api/devices/hall/board")).GetProperty("components")[0];
        Assert.Equal("text", c.GetProperty("type").GetString());
        Assert.Equal("center", c.GetProperty("align").GetString());
        Assert.Equal(24, c.GetProperty("size").GetInt32());
        Assert.Equal(JsonValueKind.Null, c.GetProperty("background").ValueKind);
    }

    [Theory]
    [InlineData("""{"components":[{"type":"text","w":4,"h":40}]}""", "components[0].w")]
    [InlineData("""{"components":[{"type":"image","w":40,"h":40,"pictureId":"0123456789abcdef"}]}""", "components[0].pictureId")]
    [InlineData("""{"components":[{"type":"image","w":40,"h":40,"pictureId":"../../device"}]}""", "components[0].pictureId")]
    [InlineData("""{"components":[{"type":"text","w":40,"h":40,"align":"middle"}]}""", "components[0].align")]
    [InlineData("""{"components":[{"type":"chart","w":40,"h":40}]}""", null)]
    [InlineData("""{"components":[{"w":40,"h":40}]}""", null)]
    [InlineData("""{"components":null}""", "components")]
    [InlineData("null", "board")]
    [InlineData("not json", "board")]
    public async Task InvalidBoard_Is400_AndChangesNothing(string json, string? field)
    {
        await _app.CreateDeviceAsync("hall");
        var keys = await ErrorKeys(await _admin.PutAsync("/api/devices/hall/board", Json(json)));
        if (field is not null) Assert.Equal([field], keys);
        Assert.NotEmpty(await ErrorKeys(await _admin.PostAsync("/api/devices/hall/board/preview", Json(json))));
        Assert.False(File.Exists(Path.Combine(_app.DataDir, "devices", "hall", "board.json")));
    }

    [Fact]
    public async Task Preview_DrawsWithoutSaving()
    {
        await _app.CreateDeviceAsync("hall");
        var res = await _admin.PostAsync("/api/devices/hall/board/preview", Json("""{"components":[{"type":"text","x":0,"y":0,"w":80,"h":40,"background":0}]}"""));
        Assert.Equal("image/png", res.Content.Headers.ContentType!.MediaType);
        using var preview = SKBitmap.Decode(await res.Content.ReadAsByteArrayAsync());
        Assert.Equal((792, 272), (preview.Width, preview.Height));
        Assert.Equal(0, preview.GetPixel(10, 10).Red);

        using var saved = SKBitmap.Decode(await _admin.GetByteArrayAsync("/api/devices/hall/board.png"));
        Assert.Equal(255, saved.GetPixel(10, 10).Red);
    }

    [Fact]
    public async Task Picture_UploadUseDelete()
    {
        await _app.CreateDeviceAsync("hall");
        var id = await UploadAsync(TestImages.SolidPng(20, 10, SKColors.Black));
        Assert.Equal(id, await UploadAsync(TestImages.SolidPng(20, 10, SKColors.Black))); // same content, same picture

        var list = await _admin.GetFromJsonAsync<JsonElement>("/api/pictures");
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(20, list[0].GetProperty("width").GetInt32());
        Assert.Equal("photo.png", list[0].GetProperty("name").GetString());
        Assert.Equal("image/png", (await _admin.GetAsync($"/api/pictures/{id}")).Content.Headers.ContentType!.MediaType);

        var board = $$"""{"components":[{"type":"image","x":0,"y":0,"w":100,"h":50,"pictureId":"{{id}}"}]}""";
        Assert.Equal(HttpStatusCode.OK, (await _admin.PutAsync("/api/devices/hall/board", Json(board))).StatusCode);
        using var png = SKBitmap.Decode(await _admin.GetByteArrayAsync("/api/devices/hall/board.png"));
        Assert.Equal(0, png.GetPixel(50, 25).Red);

        var inUse = await _admin.DeleteAsync($"/api/pictures/{id}");
        Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
        Assert.Contains("hall", await inUse.Content.ReadAsStringAsync());

        await _admin.PutAsync("/api/devices/hall/board", Json("""{"components":[]}"""));
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"/api/pictures/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync($"/api/pictures/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.DeleteAsync($"/api/pictures/{id}")).StatusCode);
    }

    [Fact]
    public async Task Picture_RejectsNonImage_AndMissingFile()
    {
        Assert.Equal(["file"], await ErrorKeys(await _admin.PostAsync("/api/pictures", FileForm("hello"u8.ToArray(), "a.txt"))));
        Assert.Equal(["file"], await ErrorKeys(await _admin.PostAsync("/api/pictures", new MultipartFormDataContent { { new StringContent("x"), "other" } })));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await _admin.PostAsync("/api/pictures", Json("{}"))).StatusCode);
    }

    [Fact]
    public async Task Parameters_UseTheDeviceTimeZone()
    {
        await _app.CreateDeviceAsync("hall", new { timeZone = "Europe/Warsaw" });
        var utc = await _admin.GetFromJsonAsync<JsonElement>("/api/parameters");
        var local = await _admin.GetFromJsonAsync<JsonElement>("/api/parameters?device=hall");
        Assert.Equal("12:00", utc[0].GetProperty("value").GetString());
        Assert.Equal("13:00", local[0].GetProperty("value").GetString());
        Assert.Equal("time", local[0].GetProperty("type").GetString());
        Assert.Equal("21.11.2026", local[1].GetProperty("value").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync("/api/parameters?device=ghost")).StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/devices/hall/board")]
    [InlineData("PUT", "/api/devices/hall/board")]
    [InlineData("POST", "/api/devices/hall/board/preview")]
    [InlineData("GET", "/api/devices/hall/board.png")]
    [InlineData("GET", "/api/pictures")]
    [InlineData("POST", "/api/pictures")]
    [InlineData("GET", "/api/pictures/0123456789abcdef")]
    [InlineData("DELETE", "/api/pictures/0123456789abcdef")]
    [InlineData("GET", "/api/parameters")]
    public async Task EverythingNeedsTheAdminKey(string method, string path)
    {
        using var client = _app.CreateClient();
        HttpContent? content = method is "GET" or "DELETE" ? null : path == "/api/pictures" ? FileForm([1], "a.png") : Json("{}");
        var res = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = content });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Theory]
    [InlineData("/api/devices/ghost/board")]
    [InlineData("/api/devices/ghost/board.png")]
    [InlineData("/api/devices/Bad_Id/board")]
    public async Task UnknownDevice_Is404(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.GetAsync(path)).StatusCode);
}
