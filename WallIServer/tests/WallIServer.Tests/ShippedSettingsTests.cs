using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace WallIServer.Tests;

/// <summary>The settings the server ships with: the repository is public, so none of them may be a secret.</summary>
public class ShippedSettingsTests
{
    /// <summary>The app with only its own settings files, as an installed server has them.</summary>
    private sealed class ShippedApp : WebApplicationFactory<Program>
    {
        public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "walliserver-tests", Guid.NewGuid().ToString("N"));
        public string? AdminKey { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var extra = new Dictionary<string, string?> { ["WallIServer:DataDirectory"] = DataDir };
                if (AdminKey is not null) extra["WallIServer:AdminApiKey"] = AdminKey;
                config.AddInMemoryCollection(extra);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && Directory.Exists(DataDir)) Directory.Delete(DataDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)] // not set anywhere: appsettings.json must not bring one
    [InlineData("")]
    public void WithoutAnAdminKey_TheServerRefusesToStart(string? key)
    {
        using var app = new ShippedApp { AdminKey = key };
        Assert.Throws<OptionsValidationException>(() => app.CreateClient());
    }

    [Theory]
    [InlineData("contraseña1")] // browsers can't send these in a header, or the server can't read them
    [InlineData("zażółć-gęślą")]
    [InlineData(" leading-space")] // the admin page trims
    [InlineData("trailing-space ")]
    [InlineData("control\tcharacter")]
    public void AnAdminKeyTheAdminPageCantSend_IsRefused_WithoutShowingIt(string key)
    {
        using var app = new ShippedApp { AdminKey = key };
        var ex = Assert.Throws<OptionsValidationException>(() => app.CreateClient());
        Assert.Contains("ASCII", ex.Message);
        Assert.DoesNotContain(key.Trim(), ex.Message);
    }

    [Theory]
    [InlineData("a b$c#d\"e'f\\g")]
    [InlineData("12345678")]
    public void SpecialAsciiCharacters_AreFine(string key)
    {
        using var app = new ShippedApp { AdminKey = key };
        using var client = app.CreateClient();
    }

    [Fact]
    public void WithAnAdminKey_ItStarts()
    {
        using var app = new ShippedApp { AdminKey = "a-long-random-secret" };
        using var client = app.CreateClient();
        Assert.Equal("a-long-random-secret", app.Services.GetRequiredService<IOptions<WallIServerOptions>>().Value.AdminApiKey);
    }
}
