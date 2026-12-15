using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Underdome.Server.Catalog.Remote;

namespace Underdome.Server.Tests.Catalog.Remote;

/// <summary>Monitor di opzioni fisso per i test diretti dei componenti.</summary>
internal sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
{
    public StaticOptionsMonitor(T value)
    {
        CurrentValue = value;
    }

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

// Req: D-35, SC-13, SV-04 - piano 048, criterio 4: controllo degli IP al momento della connessione (DNS rebinding).
public sealed class GuardedConnectCallbackTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static GuardedConnectCallback Create(
        IDnsResolver dns,
        ISocketConnector connector,
        RemoteFetchOptions? options = null,
        ILocalNetworkAddresses? local = null)
        => new(
            dns,
            connector,
            local ?? new FakeLocalNetworks(),
            new StaticOptionsMonitor<RemoteFetchOptions>(options ?? RemoteMediaTestHost.ValidOptions()),
            NullLogger<GuardedConnectCallback>.Instance);

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task MixedDnsAnswer_WithOnePrivateAddress_RejectsWholeConnection_WithoutConnecting()
    {
        var dns = new FakeDnsResolver("93.184.215.14", "10.0.0.1");
        var connector = new FakeSocketConnector();
        var callback = Create(dns, connector);

        var ex = await Assert.ThrowsAsync<RemoteFetchException>(
            () => callback.ConnectAsync(new DnsEndPoint("img.example.com", 443), null, Ct).AsTask());

        Assert.Equal(RemoteFetchError.AddressNotAllowed, ex.Error);
        Assert.Empty(connector.Attempts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Ipv6Disabled_DnsAnswersOnlyAaaa_NoIpv6Connection_DnsFailed()
    {
        var dns = new FakeDnsResolver("2606:4700::1");
        var connector = new FakeSocketConnector();
        var callback = Create(dns, connector);

        var ex = await Assert.ThrowsAsync<RemoteFetchException>(
            () => callback.ConnectAsync(new DnsEndPoint("img.example.com", 443), null, Ct).AsTask());

        Assert.Equal(RemoteFetchError.DnsFailed, ex.Error);
        Assert.Empty(connector.Attempts);
        Assert.All(dns.Requests, r => Assert.False(r.AllowIpv6));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task DnsRebinding_OneResolutionPerConnection_ConnectsOnlyToValidatedAddress()
    {
        var dns = new FakeDnsResolver((_, call) => call == 1
            ? [IPAddress.Parse("93.184.215.14")]
            : [IPAddress.Loopback]);
        var connector = new FakeSocketConnector();
        var callback = Create(dns, connector);
        var info = new RemoteFetchConnectionInfo();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://rebind.example.com/x.png");
        request.Options.Set(RemoteFetchConnectionInfo.OptionsKey, info);

        await using (var stream = await callback.ConnectAsync(new DnsEndPoint("rebind.example.com", 443), request, Ct))
        {
            Assert.NotNull(stream);
        }

        Assert.Equal(1, dns.Calls);
        var attempt = Assert.Single(connector.Attempts);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("93.184.215.14"), 443), attempt);
        Assert.Equal("93.184.215.14", info.RemoteAddress);

        // Seconda connessione: il DNS ora risponde 127.0.0.1 e la connessione viene rifiutata prima del socket.
        var ex = await Assert.ThrowsAsync<RemoteFetchException>(
            () => callback.ConnectAsync(new DnsEndPoint("rebind.example.com", 443), null, Ct).AsTask());
        Assert.Equal(RemoteFetchError.AddressNotAllowed, ex.Error);
        Assert.Equal(2, dns.Calls);
        Assert.Single(connector.Attempts);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.11")]
    [InlineData("::1")]
    [Trait("Req", "SC-13")]
    public async Task LiteralBlockedAddress_IsRejected_WithoutDnsNorConnection(string host)
    {
        var dns = new FakeDnsResolver("93.184.215.14");
        var connector = new FakeSocketConnector();
        var callback = Create(dns, connector);

        var ex = await Assert.ThrowsAsync<RemoteFetchException>(
            () => callback.ConnectAsync(new DnsEndPoint(host, 443), null, Ct).AsTask());

        Assert.Equal(RemoteFetchError.AddressNotAllowed, ex.Error);
        Assert.Equal(0, dns.Calls);
        Assert.Empty(connector.Attempts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task AddressInServerLocalNetwork_IsRejected()
    {
        var dns = new FakeDnsResolver("203.0.114.7");
        var connector = new FakeSocketConnector();
        var callback = Create(dns, connector, local: new FakeLocalNetworks("203.0.114.0/24"));

        var ex = await Assert.ThrowsAsync<RemoteFetchException>(
            () => callback.ConnectAsync(new DnsEndPoint("img.example.com", 443), null, Ct).AsTask());

        Assert.Equal(RemoteFetchError.AddressNotAllowed, ex.Error);
        Assert.Empty(connector.Attempts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task PortNotAllowed_IsRejected_WithoutDns()
    {
        var dns = new FakeDnsResolver("93.184.215.14");
        var connector = new FakeSocketConnector();
        var callback = Create(dns, connector);

        var ex = await Assert.ThrowsAsync<RemoteFetchException>(
            () => callback.ConnectAsync(new DnsEndPoint("img.example.com", 8443), null, Ct).AsTask());

        Assert.Equal(RemoteFetchError.PortNotAllowed, ex.Error);
        Assert.Equal(0, dns.Calls);
        Assert.Empty(connector.Attempts);
    }

    [Fact]
    [Trait("Req", "D-35")]
    public async Task FirstAddressRefused_TriesNextValidatedAddress()
    {
        var dns = new FakeDnsResolver("93.184.215.14", "93.184.215.15");
        var connector = new FakeSocketConnector(ep => ep.Address.Equals(IPAddress.Parse("93.184.215.14"))
            ? throw new SocketException((int)SocketError.ConnectionRefused)
            : new MemoryStream());
        var callback = Create(dns, connector);

        await using var stream = await callback.ConnectAsync(new DnsEndPoint("img.example.com", 443), null, Ct);

        Assert.Equal(2, connector.Attempts.Count);
        Assert.Equal("93.184.215.15", callback.GetLastConnectedAddress("img.example.com", 443));
    }

    [Fact]
    [Trait("Req", "D-35")]
    public async Task AllAddressesRefused_ThrowsSocketException_MappedToConnectionFailed()
    {
        var dns = new FakeDnsResolver("93.184.215.14");
        var connector = new FakeSocketConnector(_ => throw new SocketException((int)SocketError.ConnectionRefused));
        var callback = Create(dns, connector);

        var ex = await Assert.ThrowsAsync<SocketException>(
            () => callback.ConnectAsync(new DnsEndPoint("img.example.com", 443), null, Ct).AsTask());

        Assert.Equal(RemoteFetchError.ConnectionFailed, RemoteMediaImporter.MapException(ex));
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-10")]
    public void MapException_TranslatesNetworkErrors()
    {
        Assert.Equal(RemoteFetchError.DnsFailed, RemoteMediaImporter.MapException(
            new HttpRequestException("x", new SocketException((int)SocketError.HostNotFound))));
        Assert.Equal(RemoteFetchError.DnsFailed, RemoteMediaImporter.MapException(new SocketException((int)SocketError.NoData)));
        Assert.Equal(RemoteFetchError.NoInternet, RemoteMediaImporter.MapException(new SocketException((int)SocketError.NetworkUnreachable)));
        Assert.Equal(RemoteFetchError.NoInternet, RemoteMediaImporter.MapException(new SocketException((int)SocketError.TryAgain)));
        Assert.Equal(RemoteFetchError.TlsFailed, RemoteMediaImporter.MapException(
            new HttpRequestException("x", new System.Security.Authentication.AuthenticationException())));
        Assert.Equal(RemoteFetchError.ConnectionFailed, RemoteMediaImporter.MapException(new SocketException((int)SocketError.ConnectionReset)));
        Assert.Equal(RemoteFetchError.ConnectionFailed, RemoteMediaImporter.MapException(new SocketException((int)SocketError.TimedOut)));
        Assert.Equal(RemoteFetchError.AddressNotAllowed, RemoteMediaImporter.MapException(
            new HttpRequestException("x", new RemoteFetchException(RemoteFetchError.AddressNotAllowed))));
        Assert.Null(RemoteMediaImporter.MapException(new InvalidOperationException()));
    }
}
