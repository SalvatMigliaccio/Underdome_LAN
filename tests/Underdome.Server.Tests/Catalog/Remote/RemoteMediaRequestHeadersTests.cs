using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Server.Catalog;
using Underdome.Server.Catalog.Remote;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Tests.Panel;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, SC-13 - piano 048, criterio 6: richieste in uscita pulite e gestore primario blindato.
public sealed class RemoteMediaRequestHeadersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task OutgoingRequest_HasOnlyConfiguredHeaders_NoPanelCookiesCsrfOrReferer()
    {
        var handler = new FakeRemoteHandler(_ => FakeRemoteHandler.Image(TestImageFactory.CreatePng(64, 64), "image/png"));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/media/from-url")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { url = "https://img.example.com/x.png" }),
        })
        {
            request.Headers.Add(PanelAuthentication.CsrfHeaderName, csrf);
            request.Headers.Referrer = new Uri("https://localhost/catalogo");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "pannello");
            using var response = await http.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        var captured = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, captured.Method);
        Assert.Equal("Mozilla/5.0 (Windows NT 10.0; Win64; x64)", captured.Headers["User-Agent"]);
        Assert.Equal(RemoteMediaImporter.AcceptHeaderValue, captured.Headers["Accept"]);
        Assert.DoesNotContain("avif", captured.Headers["Accept"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("*/*", captured.Headers["Accept"], StringComparison.Ordinal);
        Assert.Equal("identity", captured.Headers["Accept-Encoding"]);
        Assert.Equal(3, captured.Headers.Count);
        foreach (var forbidden in new[] { "Cookie", "Authorization", "Referer", PanelAuthentication.CsrfHeaderName })
        {
            Assert.False(captured.Headers.ContainsKey(forbidden), $"Header vietato nella richiesta in uscita: {forbidden}");
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    public void PrimaryHandler_IsHardened()
    {
        var options = RemoteMediaTestHost.ValidOptions();
        var callback = new GuardedConnectCallback(
            new FakeDnsResolver(),
            new FakeSocketConnector(),
            new FakeLocalNetworks(),
            new StaticOptionsMonitor<RemoteFetchOptions>(options),
            NullLogger<GuardedConnectCallback>.Instance);

        using var handler = CatalogServiceCollectionExtensions.CreateRemoteMediaHandler(options, callback);

        Assert.False(handler.UseProxy);
        Assert.Null(handler.Proxy);
        Assert.False(handler.UseCookies);
        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.NotNull(handler.ConnectCallback);
        Assert.Null(handler.Credentials);
        Assert.Null(handler.DefaultProxyCredentials);
        Assert.False(handler.PreAuthenticate);
        Assert.Null(handler.SslOptions.RemoteCertificateValidationCallback);
        Assert.Null(handler.SslOptions.ClientCertificates);
        Assert.Equal(64, handler.MaxResponseHeadersLength);
        Assert.Equal(TimeSpan.FromSeconds(5), handler.ConnectTimeout);
        Assert.Equal(2, handler.MaxConnectionsPerServer);
    }
}
