using System.Net;
using Microsoft.Extensions.Logging;
using Underdome.Server.Panel.Hosting;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: SC-13, SC-14, NF-09 - serving SPA web/panel/dist, fallback solo rotte client, CSP senza 'unsafe-inline' e validazione StaticRoot (piano 020, criterio 6).
public sealed class PanelSpaHostingTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "SC-14")]
    [Trait("Req", "NF-09")]
    public async Task StaticSpaAndClientRoutes_ReturnHtmlWithStrictCspAndSecurityHeaders_WhileReservedAndMissingAssetsReturn404()
    {
        using var spaDir = new TempDirectory("spa");
        var indexHtml = "<!doctype html><html lang=\"it\"><head><title>Underdome</title></head><body><div id=\"root\"></div></body></html>";
        await File.WriteAllTextAsync(Path.Combine(spaDir.Path, "index.html"), indexHtml, TestContext.Current.CancellationToken);

        var assetsDir = Path.Combine(spaDir.Path, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllTextAsync(Path.Combine(assetsDir, "app.abc123.js"), "console.log('ok');", TestContext.Current.CancellationToken);

        await using var factory = PanelAuthTestHost.Create(
            extraSettings: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Panel:ServeStaticPanel"] = "true",
                ["Panel:StaticRoot"] = spaDir.Path,
            });
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        var ct = TestContext.Current.CancellationToken;

        // 1. GET / e GET /cassa e GET /catalogo -> 200 HTML con CSP rigorosa (senza 'unsafe-inline') e Cache-Control: no-cache
        foreach (var route in new[] { "/", "/cassa", "/catalogo", "/impostazioni/tariffe" })
        {
            using var res = await client.GetAsync(route, ct);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
            Assert.Equal("no-cache", res.Headers.CacheControl?.ToString());
            AssertSecurityHeaders(res);

            var body = await res.Content.ReadAsStringAsync(ct);
            Assert.Contains("<div id=\"root\"></div>", body, StringComparison.Ordinal);
        }

        // 2. HEAD /cassa -> 200 con stessi header
        using (var headReq = new HttpRequestMessage(HttpMethod.Head, "/cassa"))
        using (var headRes = await client.SendAsync(headReq, ct))
        {
            Assert.Equal(HttpStatusCode.OK, headRes.StatusCode);
            Assert.Equal("no-cache", headRes.Headers.CacheControl?.ToString());
            AssertSecurityHeaders(headRes);
        }

        // 3. Asset statico con hash in /assets/* -> 200 con Cache-Control immutable e header di sicurezza
        using (var assetRes = await client.GetAsync("/assets/app.abc123.js", ct))
        {
            Assert.Equal(HttpStatusCode.OK, assetRes.StatusCode);
            Assert.Contains("immutable", assetRes.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
            Assert.Contains("max-age=31536000", assetRes.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
            AssertSecurityHeaders(assetRes);
        }

        // 4. Prefissi riservati inesistenti, asset mancanti e metodi non-GET/HEAD -> 404 (mai 200 HTML!)
        foreach (var notFoundRoute in new[]
        {
            "/api/unknown",
            "/agent/unknown",
            "/hubs/unknown",
            "/health/unknown",
            "/assets/missing.js",
            "/missing.css",
        })
        {
            using var res = await client.GetAsync(notFoundRoute, ct);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
            AssertSecurityHeaders(res);
        }

        using (var postClientRoute = await client.PostAsync("/cassa", content: null, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, postClientRoute.StatusCode);
        }

        // 5. /health continua a rispondere 200 "ok" e /api/stations continua a rispondere 401
        using (var healthRes = await client.GetAsync("/health", ct))
        {
            Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
            Assert.Equal("ok", await healthRes.Content.ReadAsStringAsync(ct));
            AssertSecurityHeaders(healthRes);
        }

        using (var apiAuthRes = await client.GetAsync("/api/stations", ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, apiAuthRes.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task MissingStaticRootDirectory_DoesNotBlockStartup_LogsInformation_AndReturns404OnRoot()
    {
        var nonExistent = Path.Combine(Path.GetTempPath(), "underdome-missing-spa-" + Guid.NewGuid().ToString("N"));
        await using var factory = PanelAuthTestHost.Create(
            extraSettings: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Panel:ServeStaticPanel"] = "true",
                ["Panel:StaticRoot"] = nonExistent,
            });
        using var client = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false);
        var ct = TestContext.Current.CancellationToken;

        using var rootRes = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.NotFound, rootRes.StatusCode);

        var logs = factory.Logs.GetSnapshot();
        Assert.Contains(logs, r => r.Level == LogLevel.Information && r.Id.Id == 1427);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task EmptyStaticRootWhenServeEnabled_FailsStartupWithEventId1002()
    {
        await using var factory = PanelAuthTestHost.Create(
            extraSettings: new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Panel:ServeStaticPanel"] = "true",
                ["Panel:StaticRoot"] = "   ",
            });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());
        Assert.Contains(ex.Records, r => r.Level == LogLevel.Critical && r.Id.Id == 1002);
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var nosniff));
        Assert.Contains("nosniff", nosniff);

        Assert.True(response.Headers.TryGetValues("X-Frame-Options", out var frameOptions));
        Assert.Contains("DENY", frameOptions);

        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out var referrer));
        Assert.Contains("no-referrer", referrer);

        Assert.True(response.Headers.TryGetValues("Permissions-Policy", out var permissions));
        Assert.Contains(PanelSecurityHeadersMiddleware.PermissionsPolicyValue, permissions);

        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var cspValues));
        var csp = string.Join("; ", cspValues);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("default-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("style-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("img-src 'self' data: blob:", csp, StringComparison.Ordinal);
        Assert.Contains("font-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("connect-src 'self' wss://localhost;", csp, StringComparison.Ordinal);
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Opener-Policy")));
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("object-src 'none'", csp, StringComparison.Ordinal);
    }
}
