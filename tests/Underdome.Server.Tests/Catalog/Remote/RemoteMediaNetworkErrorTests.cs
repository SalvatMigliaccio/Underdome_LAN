using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Underdome.Server.Catalog.Remote;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, NF-10 - piano 048, criterio 9: errori di rete chiari in italiano; tablet senza internet; funzione disattivata.
// I casi DNS e connessione usano il SocketsHttpHandler vero con DNS e connettore finti: nessun accesso alla rete.
public sealed class RemoteMediaNetworkErrorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(SocketError.HostNotFound, HttpStatusCode.BadGateway, RemoteFetchError.DnsFailed)]
    [InlineData(SocketError.NetworkUnreachable, HttpStatusCode.ServiceUnavailable, RemoteFetchError.NoInternet)]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public async Task DnsResolverFailure_MapsToPlanCodeAndItalianMessage(SocketError socketError, HttpStatusCode status, RemoteFetchError expected)
    {
        var dns = FakeDnsResolver.Throwing(new SocketException((int)socketError));
        var connector = new FakeSocketConnector();
        await using var factory = RemoteMediaTestHost.Create(dns: dns, connector: connector);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/x.png", Ct);

        Assert.Equal(status, response.Status);
        Assert.Equal(RemoteFetchErrors.Code(expected), response.Code);
        Assert.Equal(RemoteFetchErrors.Message(expected), response.Error);
        Assert.Equal(1, dns.Calls);
        Assert.Empty(connector.Attempts);
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public async Task NetworkNotAvailable_Returns503NoInternet_WithoutDns()
    {
        var dns = new FakeDnsResolver("93.184.215.14");
        var local = new FakeLocalNetworks { Available = false };
        await using var factory = RemoteMediaTestHost.Create(dns: dns, localNetworks: local);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/x.png", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
        Assert.Equal("no-internet", response.Code);
        Assert.Equal("Il tablet non riesce a collegarsi a internet. Controlla la connessione oppure carica l'immagine da file.", response.Error);
        Assert.Equal(0, dns.Calls);
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public async Task ConnectionRefused_Returns502ConnectionFailed()
    {
        var dns = new FakeDnsResolver("93.184.215.14");
        var connector = new FakeSocketConnector(_ => throw new SocketException((int)SocketError.ConnectionRefused));
        await using var factory = RemoteMediaTestHost.Create(dns: dns, connector: connector);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/x.png", Ct);

        Assert.Equal(HttpStatusCode.BadGateway, response.Status);
        Assert.Equal("connection-failed", response.Code);
        var attempt = Assert.Single(connector.Attempts);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("93.184.215.14"), 443), attempt);
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public async Task TlsAuthenticationFailure_Returns502TlsFailed()
    {
        var handler = new FakeRemoteHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("ssl", new AuthenticationException("cert"))));
        await using var factory = RemoteMediaTestHost.Create(handler);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/x.png", Ct);

        Assert.Equal(HttpStatusCode.BadGateway, response.Status);
        Assert.Equal("tls-failed", response.Code);
        Assert.Equal("La connessione sicura con il sito non è riuscita (certificato non valido).", response.Error);
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public async Task Disabled_Returns403RemoteFetchDisabled_WithoutAnyRequest()
    {
        var handler = new FakeRemoteHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await using var factory = RemoteMediaTestHost.Create(handler, settings: new Dictionary<string, string?>
        {
            ["Catalog:RemoteFetch:Enabled"] = "false",
        });
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, "https://img.example.com/x.png", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.Status);
        Assert.Equal("remote-fetch-disabled", response.Code);
        Assert.Equal(RemoteFetchErrors.Message(RemoteFetchError.RemoteFetchDisabled), response.Error);
        Assert.Empty(handler.Requests);
    }
}
