using Underdome.Shell.Configuration;
using Underdome.Shell.Hosting;

namespace Underdome.Shell.Tests;

// Req: SC-11, SC-12, AG-06 - piano 042, par. 5.3, criterio 3.
public sealed class NavigationPolicyTests
{
    private static ShellOptions Options(string devServer = "") => new()
    {
        AppHost = "app.underdome.example",
        MediaHost = "media.underdome.example",
        DevServerUrl = devServer,
    };

    [Theory]
    [Trait("Req", "SC-11")]
    [InlineData("https://app.underdome.example/index.html", true)]
    [InlineData("https://app.underdome.example/assets/app.js?x=1#a", true)]
    [InlineData("https://APP.underdome.example/index.html", true)]
    [InlineData("https://app.underdome.example.evil.com/", false)]
    [InlineData("http://app.underdome.example/", false)]
    [InlineData("https://app.underdome.example:8443/", false)]
    [InlineData("https://user@app.underdome.example/", false)]
    [InlineData("https://media.underdome.example/a.png", false)]
    [InlineData("https://store.steampowered.com/", false)]
    [InlineData("file:///C:/Windows", false)]
    [InlineData("about:blank", false)]
    [InlineData("data:text/html,<p>x</p>", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsAllowed_Production_OnlyAppHostOverHttps(string? url, bool expected)
    {
        var policy = new NavigationPolicy(Options(), isDevelopment: false);
        Assert.Equal(expected, policy.IsAllowed(url));
        Assert.Equal(expected, policy.IsTrustedMessageSource(url));
    }

    [Fact]
    [Trait("Req", "SC-11")]
    public void IsAllowed_DevServerInProduction_Ignored()
    {
        var policy = new NavigationPolicy(Options("http://localhost:5173"), isDevelopment: false);
        Assert.Null(policy.DevServer);
        Assert.False(policy.IsAllowed("http://localhost:5173/"));
        Assert.Equal("https://app.underdome.example/index.html", policy.StartPage(Options("http://localhost:5173")));
    }

    [Fact]
    [Trait("Req", "SC-11")]
    public void IsAllowed_DevServerInDevelopment_OnlyThatOrigin()
    {
        var options = Options("http://localhost:5173");
        var policy = new NavigationPolicy(options, isDevelopment: true);
        Assert.True(policy.IsAllowed("http://localhost:5173/"));
        Assert.True(policy.IsAllowed("http://localhost:5173/src/main.tsx"));
        Assert.False(policy.IsAllowed("http://localhost:5174/"));
        Assert.False(policy.IsAllowed("https://localhost:5173/"));
        Assert.False(policy.IsAllowed("https://store.steampowered.com/"));
        Assert.True(policy.IsAllowed("https://app.underdome.example/index.html"));
        Assert.Equal("http://localhost:5173/", policy.StartPage(options));
    }

    [Theory]
    [Trait("Req", "SC-11")]
    [InlineData("http://localhost:5173", true)]
    [InlineData("http://localhost:5173/", true)]
    [InlineData("http://localhost", false)]
    [InlineData("https://localhost:5173", false)]
    [InlineData("http://127.0.0.1:5173", false)]
    [InlineData("http://evil.com:5173", false)]
    [InlineData("http://localhost:5173/path", false)]
    [InlineData("http://user@localhost:5173", false)]
    [InlineData("", false)]
    public void ParseDevServer_OnlyHttpLocalhostWithPort(string value, bool valid)
    {
        Assert.Equal(valid, NavigationPolicy.ParseDevServer(value) is not null);
    }
}
