using System.Net;
using Underdome.Server.Catalog.Remote;
using IPNetwork = System.Net.IPNetwork;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, SC-13, SV-04, NF-09 - piano 048, criterio 4: intervalli sempre bloccati, reti configurate e locali.
public sealed class EgressAddressPolicyTests
{
    private static EgressAddressPolicy Policy(bool allowIpv6 = false, string[]? blocked = null, params string[] local)
    {
        var options = RemoteMediaTestHost.ValidOptions();
        options.AllowIpv6 = allowIpv6;
        options.BlockedNetworks = [.. blocked ?? []];
        return new EgressAddressPolicy(options, [.. local.Select(IPNetwork.Parse)]);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.11")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("198.18.0.1")]
    [InlineData("192.0.0.8")]
    [InlineData("192.0.2.1")]
    [InlineData("198.51.100.1")]
    [InlineData("203.0.113.1")]
    [InlineData("192.88.99.1")]
    [InlineData("240.0.0.1")]
    [Trait("Req", "SC-13")]
    public void IsAllowed_ReservedIpv4_IsBlocked(string ip)
    {
        Assert.False(Policy().IsAllowed(IPAddress.Parse(ip)));
        // Nemmeno con IPv6 attivo gli intervalli costanti si aprono.
        Assert.False(Policy(allowIpv6: true).IsAllowed(IPAddress.Parse(ip)));
    }

    [Theory]
    [InlineData("93.184.215.14")]
    [InlineData("8.8.8.8")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [Trait("Req", "SC-13")]
    public void IsAllowed_PublicIpv4_IsAllowed(string ip)
    {
        Assert.True(Policy().IsAllowed(IPAddress.Parse(ip)));
    }

    [Theory]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:192.168.1.5")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("100::1")]
    [InlineData("2002:7f00:1::")]
    [InlineData("2001:0:1::")]
    [InlineData("2001:db8::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [Trait("Req", "SC-13")]
    public void IsAllowed_ReservedIpv6WithIpv6Enabled_IsBlocked(string ip)
    {
        Assert.False(Policy(allowIpv6: true).IsAllowed(IPAddress.Parse(ip)));
    }

    // Req: D-35, SC-13, SV-04 - piano 050, criterio 3: IPv4-compatibili (::/96) e IPv4 tradotti SIIT (::ffff:0:0:0/96).
    [Theory]
    [InlineData("::7f00:1")]
    [InlineData("::a00:1")]
    [InlineData("::808:808")]
    [InlineData("::ffff:0:7f00:1")]
    [InlineData("::ffff:0:808:808")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    [Trait("Req", "SV-04")]
    public void IsAllowed_Ipv4CompatibleAndSiitWithIpv6Enabled_IsBlocked(string ip)
    {
        Assert.False(Policy(allowIpv6: true).IsAllowed(IPAddress.Parse(ip)));
    }

    [Theory]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("2606:4700::1")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    public void IsAllowed_MappedPublicIpv4AndGlobalIpv6WithIpv6Enabled_StillAllowed(string ip)
    {
        Assert.True(Policy(allowIpv6: true).IsAllowed(IPAddress.Parse(ip)));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void IsAllowed_GlobalIpv6_AllowedOnlyWhenIpv6Enabled()
    {
        var address = IPAddress.Parse("2606:4700::1");

        Assert.True(Policy(allowIpv6: true).IsAllowed(address));
        Assert.False(Policy(allowIpv6: false).IsAllowed(address));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void IsAllowed_Ipv4MappedPublic_IsCheckedAsIpv4()
    {
        Assert.True(Policy().IsAllowed(IPAddress.Parse("::ffff:93.184.215.14")));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public void IsAllowed_LocalNetworkAndBlockedNetworks_AreBlocked()
    {
        var policy = Policy(blocked: ["198.100.0.0/16"], local: "203.0.114.0/24");

        Assert.False(policy.IsAllowed(IPAddress.Parse("203.0.114.7")));
        Assert.False(policy.IsAllowed(IPAddress.Parse("198.100.3.3")));
        Assert.True(policy.IsAllowed(IPAddress.Parse("203.0.115.7")));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void IsAllowed_ServerOwnGlobalIpv6Prefix_IsBlockedWhenIpv6Enabled()
    {
        var policy = Policy(allowIpv6: true, local: ["2a01:4f8:1:2::/64", "2a01:4f8:1:2::10/128"]);

        Assert.False(policy.IsAllowed(IPAddress.Parse("2a01:4f8:1:2::99")));
        Assert.True(policy.IsAllowed(IPAddress.Parse("2a01:4f8:1:3::99")));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void MaskAddress_ProducesNetworkBase()
    {
        Assert.Equal(IPAddress.Parse("192.168.1.0"), SystemLocalNetworkAddresses.MaskAddress(IPAddress.Parse("192.168.1.77"), 24));
        Assert.Equal(IPAddress.Parse("172.16.0.0"), SystemLocalNetworkAddresses.MaskAddress(IPAddress.Parse("172.20.3.4"), 12));
        Assert.Equal(IPAddress.Parse("2a01:4f8::"), SystemLocalNetworkAddresses.MaskAddress(IPAddress.Parse("2a01:4f8::1"), 64));
    }
}
