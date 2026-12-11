using System.Net;
using Microsoft.Extensions.Options;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Wake;

// Req: WL-01, RT-04, NF-09 - risoluzione broadcast diretto dalla sottorete, fallback configurazione e 255.255.255.255,
// piu' validazione opzioni Wake:* all'avvio (piano 014, criterio 2).
public sealed class BroadcastAddressResolverTests
{
    private static readonly FakeNetworkInterfaceProvider DualNicProvider = new(
        new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0")),
        new NetworkInterfaceSubnet(IPAddress.Parse("10.0.0.2"), IPAddress.Parse("255.0.0.0")));

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    public void Resolve_LastIpInMatchingSubnet_ReturnsDirectedBroadcast()
    {
        var resolver = CreateResolver(DualNicProvider, configured: ["192.168.99.255"]);

        var targets = resolver.Resolve("192.168.1.23");

        var target = Assert.Single(targets);
        Assert.Equal(IPAddress.Parse("192.168.1.255"), target);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    public void Resolve_LastIpInSecondSubnet_ReturnsSecondDirectedBroadcast()
    {
        var resolver = CreateResolver(DualNicProvider, configured: []);

        var targets = resolver.Resolve("10.42.0.99");

        var target = Assert.Single(targets);
        Assert.Equal(IPAddress.Parse("10.255.255.255"), target);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    [Trait("Req", "NF-09")]
    public void Resolve_LastIpOutsideLocalSubnets_UsesConfiguredBroadcastAddresses()
    {
        var resolver = CreateResolver(DualNicProvider, configured: ["192.168.1.255", "10.0.0.255"]);

        var targets = resolver.Resolve("172.16.0.9");

        Assert.Equal(
            [IPAddress.Parse("192.168.1.255"), IPAddress.Parse("10.0.0.255")],
            targets);
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    [InlineData("172.16.0.9")]
    [InlineData(null)]
    [InlineData("")]
    public void Resolve_NoMatchingSubnetAndEmptyConfiguration_FallsBackToLimitedBroadcast(string? lastIp)
    {
        var resolver = CreateResolver(DualNicProvider, configured: []);

        var targets = resolver.Resolve(lastIp);

        var target = Assert.Single(targets);
        Assert.Equal(IPAddress.Broadcast, target);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    public void Resolve_Ipv4MappedIpv6LastIp_ReturnsDirectedBroadcast()
    {
        var resolver = CreateResolver(DualNicProvider, configured: []);

        var targets = resolver.Resolve("::ffff:192.168.1.23");

        var target = Assert.Single(targets);
        Assert.Equal(IPAddress.Parse("192.168.1.255"), target);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("Wake:Port", "0")]
    [InlineData("Wake:Port", "65536")]
    [InlineData("Wake:Repeat", "0")]
    [InlineData("Wake:RepeatDelayMilliseconds", "-1")]
    [InlineData("Wake:ScheduleCheckSeconds", "0")]
    [InlineData("Wake:ScheduleGraceMinutes", "0")]
    [InlineData("Wake:MonitorIntervalSeconds", "0")]
    [InlineData("Wake:BroadcastAddresses:0", "not-an-ip")]
    [InlineData("Wake:BroadcastAddresses:0", "0.0.0.0")]
    [InlineData("Wake:BroadcastAddresses:0", "::1")]
    [InlineData("Wake:BroadcastAddresses:0", "8.8.8.8")]
    [InlineData("Wake:BroadcastAddresses:0", "224.0.0.1")]
    [InlineData("Wake:BroadcastAddresses:0", "127.0.0.1")]
    public async Task InvalidWakeOptions_FailsOnStartWithEventId1002(string key, string value)
    {
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => _ = factory.Server);
        Assert.Contains(ex.Records, r => r.Id.Id == 1002);
    }

    private static BroadcastAddressResolver CreateResolver(INetworkInterfaceProvider interfaces, IReadOnlyList<string> configured)
    {
        var options = Options.Create(new WakeOptions
        {
            Port = 9,
            Repeat = 3,
            RepeatDelayMilliseconds = 100,
            BroadcastAddresses = [.. configured],
            ScheduleCheckSeconds = 30,
            ScheduleGraceMinutes = 10,
            MonitorIntervalSeconds = 5,
        });
        return new BroadcastAddressResolver(interfaces, options);
    }
}
