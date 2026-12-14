using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Underdome.Server.Panel.Hosting;

namespace Underdome.Server.Tests.Panel;

// Req: SC-14, SC-13 - CSP con WebSocket legato all'host della richiesta, COOP, niente HSTS (piano 030, par. 5.1, Q55).
public sealed partial class PanelSecurityHeadersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    [InlineData("/")]
    [InlineData("/api/auth/csrf")]
    public async Task Responses_HaveHostBoundWssConnectSrc_Coop_AndNoHsts(string path)
    {
        await using var factory = PanelAuthTestHost.Create();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://tablet.lan:5443"),
            AllowAutoRedirect = false,
        });

        using var response = await client.GetAsync(path, Ct);

        var csp = string.Join("; ", response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("connect-src 'self' wss://tablet.lan:5443;", csp, StringComparison.Ordinal);
        Assert.DoesNotMatch(GenericWssPattern(), csp);
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Opener-Policy")));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Theory]
    [Trait("Req", "SC-14")]
    [InlineData("")]
    [InlineData("evil.lan;script-src *")]
    [InlineData("evil lan")]
    [InlineData("evil.lan/path")]
    [InlineData("evil'lan")]
    public void BuildContentSecurityPolicy_InvalidHost_FallsBackToSelfOnly(string host)
    {
        var csp = PanelSecurityHeadersMiddleware.BuildContentSecurityPolicy(new HostString(host));

        Assert.Contains("connect-src 'self';", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("wss", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src *", csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("object-src 'none'", csp, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SC-14")]
    [InlineData("localhost", "wss://localhost;")]
    [InlineData("192.168.1.10:5443", "wss://192.168.1.10:5443;")]
    [InlineData("[::1]:5443", "wss://[::1]:5443;")]
    public void BuildContentSecurityPolicy_ValidHost_AddsOnlyThatWebSocketOrigin(string host, string expected)
    {
        var csp = PanelSecurityHeadersMiddleware.BuildContentSecurityPolicy(new HostString(host));

        Assert.Contains("connect-src 'self' " + expected, csp, StringComparison.Ordinal);
        Assert.DoesNotMatch(GenericWssPattern(), csp);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
    }

    /// <summary><c>wss:</c> non seguito da <c>//</c>, cioe' lo schema generico.</summary>
    [GeneratedRegex("wss:(?!//)")]
    private static partial Regex GenericWssPattern();
}
