using Microsoft.AspNetCore.Hosting;
using WallIServer.Security;

namespace WallIServer.Tests;

/// <summary>
/// Kestrel listens on all networks, port 80 if need be, when it can't make sense of an address. A typo in
/// the settings must not open a server that was meant for one machine.
/// </summary>
public class ListenAddressTests
{
    [Theory]
    [InlineData("http://127.0.0.1:5080")]
    [InlineData("http://0.0.0.0:80")]
    [InlineData("http://192.168.1.5:65535")]
    [InlineData("http://[::]:5080")]
    [InlineData("http://[fd00::5]:5080")]
    [InlineData("http://localhost:5080")]
    [InlineData("http://*:5080")]
    [InlineData("http://+:5080")]
    [InlineData("http://127.0.0.1:5080/")]
    [InlineData("https://0.0.0.0:5443")]
    public void AClearAddress_IsAccepted(string url) => Assert.Null(ListenAddress.Problem(url));

    [Theory]
    [InlineData("http://127.0.0.1:abc")]
    [InlineData("http://127.0.0.1:")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://127.0.0.1:70000")]
    [InlineData("http://127.0.0.1:0")] // another port after every start
    [InlineData("http://127.0.0.1:-1")]
    [InlineData("http://127.0.0.1: 5080")]
    [InlineData("http://127.0.0.l:5080")] // the letter l
    [InlineData("http://127.0.0:5080")]   // valid shorthand for 127.0.0.0, surely not meant
    [InlineData("http://nas:5080")]       // Kestrel would listen on all networks
    [InlineData("http://:5080")]
    [InlineData("http://[127.0.0.1]:5080")] // brackets are for IPv6; Kestrel would listen on all networks
    [InlineData("http://[1]:5080")]
    [InlineData("http://::1:5080")]
    [InlineData("127.0.0.1:5080")]
    [InlineData("")]
    public void AnythingElse_IsRefused(string url) => Assert.Contains(url, ListenAddress.Problem(url));

    [Fact]
    public void TheServerDoesNotStart_WithAWrongAddress()
    {
        using var app = new TestApp();
        using var wrong = app.WithWebHostBuilder(b => b.UseSetting("Kestrel:Endpoints:Http:Url", "http://127.0.0.1:abc"));
        var ex = Assert.ThrowsAny<Exception>(() => wrong.CreateClient());
        Assert.Contains("http://127.0.0.1:abc", ex.ToString());
    }
}
