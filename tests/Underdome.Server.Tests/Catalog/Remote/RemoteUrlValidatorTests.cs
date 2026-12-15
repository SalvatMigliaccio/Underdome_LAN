using System.Net;
using Underdome.Server.Catalog.Remote;

namespace Underdome.Server.Tests.Catalog.Remote;

// Req: D-35, SC-13, NF-09 - piano 048, criterio 3: validazione testuale dell'indirizzo senza DNS ne' connessioni.
public sealed class RemoteUrlValidatorTests
{
    private static readonly (string Url, string Code)[] Rejected =
    [
        ("http://a.com/x.png", "https-required"),
        ("ftp://a.com/x.png", "https-required"),
        ("https://user:pw@a.com/x.png", "credentials-in-url"),
        ("https://a.com:8443/x.png", "port-not-allowed"),
        ("https://localhost/x.png", "host-not-allowed"),
        ("https://nas/x.png", "host-not-allowed"),
        ("https://pc01.lan/x.png", "host-not-allowed"),
        ("https://router.home.arpa/x", "host-not-allowed"),
        ("https://a.com/" + new string('x', 3000), "invalid-url"),
        ("https://a.com/%0d%0a", "invalid-url"),
        ("", "invalid-url"),
        ("   ", "invalid-url"),
        ("https://a.com/x\n.png", "invalid-url"),
        ("/solo/percorso.png", "invalid-url"),
        ("https://LOCALHOST./x.png", "host-not-allowed"),
        ("https://printer.local/x.png", "host-not-allowed"),
        ("https://127.0.0.1/x.png", "address-not-allowed"),
        ("https://2130706433/x.png", "address-not-allowed"),
        ("https://0x7f.0.0.1/x.png", "address-not-allowed"),
        ("https://10.0.0.1/x.png", "address-not-allowed"),
        ("https://192.168.1.11/x.png", "address-not-allowed"),
        ("https://169.254.169.254/latest/meta-data", "address-not-allowed"),
        ("https://[::1]/x.png", "address-not-allowed"),
        ("https://[::ffff:127.0.0.1]/x.png", "address-not-allowed"),
        ("https://[2606:4700::1]/x.png", "address-not-allowed"),
    ];

    public static TheoryData<string, string> RejectedUrls()
    {
        var data = new TheoryData<string, string>();
        foreach (var (url, code) in Rejected)
        {
            data.Add(url, code);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RejectedUrls))]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    public void Validate_RejectedUrl_ReturnsPlanCode(string url, string expectedCode)
    {
        var check = RemoteUrlValidator.Validate(url, null, RemoteMediaTestHost.ValidOptions());

        Assert.False(check.IsValid);
        Assert.Null(check.Uri);
        Assert.Equal(expectedCode, RemoteFetchErrors.Code(check.Error!.Value));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_Null_IsInvalidUrl()
    {
        var check = RemoteUrlValidator.Validate(null, null, RemoteMediaTestHost.ValidOptions());
        Assert.Equal(RemoteFetchError.InvalidUrl, check.Error);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-13")]
    public void Validate_AllowedHostSuffixes_AcceptsSubdomainOnly()
    {
        var options = RemoteMediaTestHost.ValidOptions();
        options.AllowedHostSuffixes = ["steamstatic.com"];

        var ok = RemoteUrlValidator.Validate("https://cdn.steamstatic.com/x.jpg", null, options);
        var exact = RemoteUrlValidator.Validate("https://steamstatic.com/x.jpg", null, options);
        var evil = RemoteUrlValidator.Validate("https://evilsteamstatic.com/x.jpg", null, options);
        var literal = RemoteUrlValidator.Validate("https://93.184.215.14/x.jpg", null, options);

        Assert.True(ok.IsValid);
        Assert.True(exact.IsValid);
        Assert.Equal(RemoteFetchError.HostNotAllowed, evil.Error);
        Assert.Equal(RemoteFetchError.HostNotAllowed, literal.Error);
    }

    [Fact]
    [Trait("Req", "D-35")]
    [Trait("Req", "NF-06")]
    public void Validate_ValidUrl_KeepsQueryDropsFragmentAndExposesOnlyHostAndPath()
    {
        var check = RemoteUrlValidator.Validate(
            "  https://Img.Example.com./dir/cover.png?token=SEGRETO#frag  ",
            null,
            RemoteMediaTestHost.ValidOptions());

        Assert.True(check.IsValid);
        Assert.Equal("https", check.Uri!.Scheme);
        Assert.Equal("?token=SEGRETO", check.Uri.Query);
        Assert.Equal(string.Empty, check.Uri.Fragment);
        Assert.Equal("img.example.com", check.Host);
        Assert.Equal("/dir/cover.png", check.SafePath);
        Assert.DoesNotContain("SEGRETO", check.SafePath, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public void Validate_LongPath_IsTruncatedTo256ForAudit()
    {
        var check = RemoteUrlValidator.Validate("https://a.com/" + new string('p', 1000), null, RemoteMediaTestHost.ValidOptions());

        Assert.True(check.IsValid);
        Assert.Equal(RemoteUrlValidator.MaxSafePathLength, check.SafePath!.Length);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_Redirect_ResolvesRelativeAndRevalidatesTarget()
    {
        var options = RemoteMediaTestHost.ValidOptions();
        var current = new Uri("https://img.example.com/a/b.png");

        var relative = RemoteUrlValidator.Validate("/img/x.png", current, options);
        var protocolRelative = RemoteUrlValidator.Validate("//pc01.lan/x.png", current, options);
        var downgrade = RemoteUrlValidator.Validate("http://img.example.com/x.png", current, options);
        var privateIp = RemoteUrlValidator.Validate("https://10.0.0.1/x.png", current, options);

        Assert.True(relative.IsValid);
        Assert.Equal("https://img.example.com/img/x.png", relative.Uri!.AbsoluteUri);
        Assert.Equal(RemoteFetchError.HostNotAllowed, protocolRelative.Error);
        Assert.Equal(RemoteFetchError.HttpsRequired, downgrade.Error);
        Assert.Equal(RemoteFetchError.AddressNotAllowed, privateIp.Error);
        Assert.Equal(IPAddress.Parse("10.0.0.1"), privateIp.BlockedAddress);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public void Validate_LiteralInServerLocalNetwork_IsRejectedWithPolicy()
    {
        var options = RemoteMediaTestHost.ValidOptions();
        var policy = new EgressAddressPolicy(options, [System.Net.IPNetwork.Parse("203.0.114.0/24")]);

        var check = RemoteUrlValidator.Validate("https://203.0.114.7/x.png", null, options, policy);

        Assert.Equal(RemoteFetchError.AddressNotAllowed, check.Error);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-35")]
    public async Task Endpoint_RejectedUrls_NeverResolveDnsNorConnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var dns = new FakeDnsResolver("93.184.215.14");
        var connector = new FakeSocketConnector();
        await using var factory = RemoteMediaTestHost.Create(dns: dns, connector: connector);
        var (http, csrf, _) = await RemoteMediaTestHost.LoginAdminAsync(factory);
        using var _http = http;

        foreach (var (url, expected) in Rejected)
        {
            var response = await RemoteMediaTestHost.PostFromUrlAsync(http, csrf, url, ct);
            Assert.Equal(expected, response.Code);
            Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        }

        Assert.Equal(0, dns.Calls);
        Assert.Empty(connector.Attempts);
    }
}
