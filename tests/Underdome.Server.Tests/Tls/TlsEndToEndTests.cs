using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: SC-13, D-24 - Kestrel vero con il certificato generato; il client fa la verifica che fara'
// l'agente in M4 (piano 008, par. 5.3, criterio 8). Nessun certificato installato negli archivi di Windows.
public sealed class TlsEndToEndTests : IAsyncLifetime
{
    private readonly UnderdomeServerFactory _factory = new UnderdomeServerFactory(Environments.Production)
        .WithSettings(new Dictionary<string, string?> { ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0" });

    private Uri _address = null!;
    private X509Certificate2 _root = null!;
    private string _pinned = null!;

    public ValueTask InitializeAsync()
    {
        _factory.UseKestrel();
        _factory.StartServer();

        var addresses = _factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        _address = new Uri(Assert.Single(addresses));
        Assert.Equal("https", _address.Scheme);

        var certs = Path.Combine(_factory.DataDirectory, "certs");
        _root = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(certs, ServerCertificateProvider.RootCertificateFileName));
        _pinned = File.ReadAllText(Path.Combine(certs, ServerCertificateProvider.RootThumbprintFileName));
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(SslProtocols.Tls12)]
    [InlineData(SslProtocols.Tls13)]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-24")]
    public async Task GetHealth_ClientPinningTheRoot_Returns200(SslProtocols protocol)
    {
        X509Certificate2? presented = null;
        var validator = new PinnedCaValidator(_root, _pinned);
        using var handler = new HttpClientHandler
        {
            SslProtocols = protocol,
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
            {
                presented = certificate is null ? null : X509CertificateLoader.LoadCertificate(certificate.RawData);
                return validator.Validate(certificate, errors);
            },
        };
        using var client = new HttpClient(handler) { BaseAddress = _address };

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // Kestrel presenta il certificato generato dal server, non quello di sviluppo.
        var expected = _factory.Services.GetRequiredService<ServerCertificateProvider>().GetServerCertificate();
        Assert.NotNull(presented);
        Assert.Equal(expected.Thumbprint, presented.Thumbprint);
        presented.Dispose();
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-24")]
    public async Task GetHealth_ClientPinningAnotherRoot_FailsHandshake()
    {
        var factory = new CertificateFactory(TimeProvider.System, new TlsOptions());
        using var otherWithKey = factory.CreateRoot("Underdome LAN Server CA");
        using var other = X509CertificateLoader.LoadCertificate(otherWithKey.RawData);
        var validator = new PinnedCaValidator(other, CertificateFactory.Sha256Thumbprint(other));
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) => validator.Validate(certificate, errors),
        };
        using var client = new HttpClient(handler) { BaseAddress = _address };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken));
        Assert.IsType<AuthenticationException>(ex.InnerException);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task GetHealth_HostNameNotInSans_FailsHandshake()
    {
        // Connessione al server vero, ma col nome "tablet-sconosciuto" (non nei SAN di prova 127.0.0.1 e
        // localhost): la CA e' quella giusta, il nome no, e l'agente rifiuta.
        var validator = new PinnedCaValidator(_root, _pinned);
        var port = _address.Port;
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(IPAddress.Loopback, port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
            SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                validator.Validate(certificate as X509Certificate2, errors) },
        };
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync(new Uri($"https://tablet-sconosciuto:{port}/health"), TestContext.Current.CancellationToken));
        Assert.IsType<AuthenticationException>(ex.InnerException);
    }

    public async ValueTask DisposeAsync()
    {
        _root?.Dispose();
        await _factory.DisposeAsync();
    }
}
