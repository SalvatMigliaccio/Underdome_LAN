using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Server.Catalog;
using Underdome.Server.Catalog.Remote;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, SC-13, SV-04 - piano 048, criterio 4: il SocketsHttpHandler vero, con il ConnectCallback e il connettore
// reale, non apre nemmeno la connessione TCP verso un ascoltatore su 127.0.0.1 (ne' per IP letterale ne' per un nome che
// il DNS finto risolve in loopback). Nessuna richiesta verso internet.
public sealed class RealHandlerLoopbackTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task RealHandler_LoopbackLiteralAndRebindingName_AreRefusedBeforeAnyTcpConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var options = RemoteMediaTestHost.ValidOptions();
            options.AllowedPorts = [port];
            var dns = new FakeDnsResolver("127.0.0.1");
            var callback = new GuardedConnectCallback(
                dns,
                new SystemSocketConnector(),
                new FakeLocalNetworks(),
                new StaticOptionsMonitor<RemoteFetchOptions>(options),
                NullLogger<GuardedConnectCallback>.Instance);

            using var handler = CatalogServiceCollectionExtensions.CreateRemoteMediaHandler(options, callback);
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

            foreach (var url in new[]
            {
                $"https://127.0.0.1:{port}/x.png",
                $"https://loopback-rebind.example.com:{port}/x.png",
            })
            {
                var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url, Ct));
                Assert.Equal(RemoteFetchError.AddressNotAllowed, RemoteMediaImporter.MapException(ex));
            }

            Assert.Equal(1, dns.Calls);
            Assert.False(listener.Pending(), "L'ascoltatore su 127.0.0.1 non deve ricevere alcuna connessione.");
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    public async Task Endpoint_WithRealHandler_NameResolvingToLoopback_Returns400AddressNotAllowed()
    {
        var ct = Ct;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var dns = new FakeDnsResolver("127.0.0.1");
            await using var factory = RemoteMediaTestHost.Create(
                dns: dns,
                connector: null,
                settings: new Dictionary<string, string?> { ["Catalog:RemoteFetch:AllowedPorts:0"] = RemoteMediaTestHost.Port(port) });
            // Connettore reale: l'unica difesa e' il controllo nel ConnectCallback.
            factory.WithServices(services =>
            {
                services.RemoveAll<ISocketConnector>();
                services.AddSingleton<ISocketConnector, SystemSocketConnector>();
            });
            var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
            using var _http = http;

            var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, $"https://cdn-rebind.example.com:{port}/x.png", ct);

            Assert.Equal(HttpStatusCode.BadRequest, response.Status);
            Assert.Equal("address-not-allowed", response.Code);
            Assert.Equal(RemoteFetchErrors.Message(RemoteFetchError.AddressNotAllowed), response.Error);
            Assert.DoesNotContain("127.0.0.1", response.Body, StringComparison.Ordinal);
            Assert.Equal(1, dns.Calls);
            Assert.False(listener.Pending());
            Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Id == 1507);
        }
        finally
        {
            listener.Stop();
        }
    }
}
