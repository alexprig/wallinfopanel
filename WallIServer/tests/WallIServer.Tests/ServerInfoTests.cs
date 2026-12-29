using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using WallIServer.Endpoints;

namespace WallIServer.Tests;

public class ServerInfoTests : IDisposable
{
    private readonly TestApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task ServerInfo_IsPublic_AndReportsDefaultPort()
    {
        using var client = _app.CreateClient(); // no X-Api-Key
        var res = await client.GetAsync("/api/server-info");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        // TestServer binds no real address, so the configured Kestrel:Endpoints:Http:Url port is used.
        Assert.Equal(5080, json.GetProperty("port").GetInt32());

        var addresses = json.GetProperty("addresses");
        Assert.Equal(JsonValueKind.Array, addresses.ValueKind);
        foreach (var a in addresses.EnumerateArray())
        {
            var text = a.GetString()!;
            Assert.True(IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork, text);
            Assert.False(text.StartsWith("127.", StringComparison.Ordinal), text);
        }
    }

    [Theory]
    [InlineData(true, "http://127.0.0.1:5080")]
    [InlineData(true, "http://localhost:5080")]
    [InlineData(true, "http://[::1]:5080")]
    [InlineData(true, "http://127.0.0.1:5080", "http://[::1]:5080")]
    [InlineData(false, "http://0.0.0.0:5080")]
    [InlineData(false, "http://[::]:5080")]
    [InlineData(false, "http://*:5080")]
    [InlineData(false, "http://+:5080")]
    [InlineData(false, "http://192.168.1.5:80")]
    [InlineData(false, "http://127.0.0.1:5080", "http://192.168.1.5:5080")]
    [InlineData(false)]
    public void LocalOnly_MeansEveryAddressIsLoopback(bool expected, params string[] urls) =>
        Assert.Equal(expected, ServerInfoEndpoint.IsLocalOnly(urls));

    [Theory]
    [InlineData("http://127.0.0.1:5080", true)]
    [InlineData("http://0.0.0.0:5080", false)]
    public async Task ServerInfo_SaysWhenOnlyThisMachineCanConnect(string url, bool localOnly)
    {
        using var app = _app.WithWebHostBuilder(b => b.UseSetting("Kestrel:Endpoints:Http:Url", url));
        using var client = app.CreateClient();
        var json = await client.GetFromJsonAsync<JsonElement>("/api/server-info");
        Assert.Equal(localOnly, json.GetProperty("localOnly").GetBoolean());
        if (localOnly) Assert.Empty(json.GetProperty("addresses").EnumerateArray()); // none of them would work
    }

    [Theory]
    [InlineData("http://192.168.1.10:5080", "192.168.1.10")] // no other address would work, e.g. Docker's 172.17.0.1
    [InlineData("http://8.8.4.4:5080", null)]                 // never a public one
    public async Task ServerInfo_WithOneAddress_ReportsOnlyThat(string url, string? expected)
    {
        using var app = _app.WithWebHostBuilder(b => b.UseSetting("Kestrel:Endpoints:Http:Url", url));
        using var client = app.CreateClient();
        var json = await client.GetFromJsonAsync<JsonElement>("/api/server-info");
        Assert.Equal(expected is null ? [] : [expected], json.GetProperty("addresses").EnumerateArray().Select(a => a.GetString()!));
    }

    [Theory]
    [InlineData("/setup/")]
    [InlineData("/setup/setup.js")]
    [InlineData("/js/walli-core.js")]
    public async Task Pages_AreCheckedForChanges_SoAnUpgradeNeverMixesOldAndNewFiles(string path)
    {
        using var client = _app.CreateClient();
        var res = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl?.NoCache);
        Assert.NotNull(res.Headers.ETag);
    }

    [Fact]
    public void OnlyPrivateLanAddressesAreReported()
    {
        // Public, CGNAT/VPN (100.64/10) and other non-RFC1918 addresses must never leak from this public endpoint.
        var lan = ServerInfoEndpoint.SelectLanAddresses(
            ["8.8.4.4", "192.168.1.112", "10.0.0.5", "100.64.1.2", "172.16.0.9", "172.32.0.1", "not-an-ip"]);
        Assert.Equal(["10.0.0.5", "172.16.0.9", "192.168.1.112"], lan);
    }
}
