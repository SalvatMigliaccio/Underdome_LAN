using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: D-24, SC-13 - CA locale e certificato del server (piano 008, criteri 2 e 3).
public sealed class CertificateFactoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);
    private readonly TlsOptions _options = new() { SubjectAlternativeNames = ["192.168.1.10", "tablet-sala"] };
    private readonly CertificateFactory _factory;

    public CertificateFactoryTests()
    {
        _factory = new CertificateFactory(new FixedTimeProvider(Now), _options);
    }

    private SubjectAlternativeNames Sans => SubjectAlternativeNames.FromConfiguration(_options.SubjectAlternativeNames);

    [Fact]
    [Trait("Req", "D-24")]
    public void CreateRoot_IsSigningOnlyCaP256WithConfiguredValidity()
    {
        using var root = _factory.CreateRoot("Underdome LAN Server CA");

        var basic = Assert.Single(root.Extensions.OfType<X509BasicConstraintsExtension>());
        Assert.True(basic.CertificateAuthority);
        Assert.True(basic.HasPathLengthConstraint);
        Assert.Equal(0, basic.PathLengthConstraint);
        Assert.True(basic.Critical);

        var usage = Assert.Single(root.Extensions.OfType<X509KeyUsageExtension>());
        Assert.Equal(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, usage.KeyUsages);
        Assert.True(usage.Critical);

        using var key = root.GetECDsaPublicKey();
        Assert.NotNull(key);
        Assert.Equal(256, key.KeySize);
        Assert.True(root.HasPrivateKey);
        Assert.Equal(root.Subject, root.Issuer);

        Assert.Equal(Now.AddHours(-1), Utc(root.NotBefore));
        Assert.Equal(TimeSpan.FromDays(3650), Utc(root.NotAfter) - Utc(root.NotBefore));
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void CreateServer_IsLeafForServerAuthWithSansAndSignedByRoot()
    {
        using var root = _factory.CreateRoot("Underdome LAN Server CA");
        using var server = _factory.CreateServer(root, Sans);

        var basic = Assert.Single(server.Extensions.OfType<X509BasicConstraintsExtension>());
        Assert.False(basic.CertificateAuthority);

        var usage = Assert.Single(server.Extensions.OfType<X509KeyUsageExtension>());
        Assert.Equal(X509KeyUsageFlags.DigitalSignature, usage.KeyUsages);
        Assert.True(usage.Critical);

        var eku = Assert.Single(server.Extensions.OfType<X509EnhancedKeyUsageExtension>());
        Assert.Contains(eku.EnhancedKeyUsages.Cast<Oid>(), o => o.Value == CertificateFactory.ServerAuthenticationOid);

        var san = Assert.Single(server.Extensions.OfType<X509SubjectAlternativeNameExtension>());
        Assert.Equal([IPAddress.Parse("192.168.1.10")], san.EnumerateIPAddresses());
        Assert.Equal(["tablet-sala"], san.EnumerateDnsNames());

        Assert.Equal("CN=Underdome LAN Server", server.Subject);
        Assert.Equal(root.Subject, server.Issuer);
        Assert.True(server.HasPrivateKey);
        Assert.Equal(16, server.SerialNumberBytes.Length);
        Assert.Equal(TimeSpan.FromDays(825), Utc(server.NotAfter) - Utc(server.NotBefore));
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void CreateServer_TwoCertificates_HaveDifferentRandomSerials()
    {
        using var root = _factory.CreateRoot("CA");
        using var first = _factory.CreateServer(root, Sans);
        using var second = _factory.CreateServer(root, Sans);

        Assert.NotEqual(first.SerialNumber, second.SerialNumber);
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void CreateServer_RootExpiresEarlier_IsClampedToRootExpiry()
    {
        var shortRoot = new CertificateFactory(new FixedTimeProvider(Now), new TlsOptions { RootValidityDays = 100 });
        using var root = shortRoot.CreateRoot("CA");
        using var server = shortRoot.CreateServer(root, Sans);

        Assert.Equal(Utc(root.NotAfter), Utc(server.NotAfter));
    }

    [Fact]
    [Trait("Req", "D-24")]
    [Trait("Req", "SC-13")]
    public void Chain_WithOnlyTheRootAsCustomTrust_ValidatesServerCertificate()
    {
        using var root = _factory.CreateRoot("Underdome LAN Server CA");
        using var server = _factory.CreateServer(root, Sans);
        using var rootPublic = X509CertificateLoader.LoadCertificate(root.RawData);

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(rootPublic);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = Now.UtcDateTime;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(CertificateFactory.ServerAuthenticationOid));

        Assert.True(chain.Build(server), string.Join("; ", chain.ChainStatus.Select(s => s.Status)));
        Assert.Equal(2, chain.ChainElements.Count);
        Assert.All(chain.ChainElements, e => Assert.Empty(e.ChainElementStatus));
    }

    [Fact]
    [Trait("Req", "D-24")]
    [Trait("Req", "SC-13")]
    public void Chain_WithAnotherRoot_Fails()
    {
        using var root = _factory.CreateRoot("Underdome LAN Server CA");
        using var other = _factory.CreateRoot("Underdome LAN Server CA");
        using var server = _factory.CreateServer(root, Sans);

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(other.RawData));
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = Now.UtcDateTime;

        Assert.False(chain.Build(server));
    }

    [Fact]
    [Trait("Req", "MN-03")]
    public void ExportPfx_ThenLoad_KeepsPrivateKey()
    {
        using var root = _factory.CreateRoot("CA");
        var pfx = CertificateFactory.ExportPfx(root);

        using var loaded = CertificateFactory.LoadPfx(pfx, X509KeyStorageFlags.EphemeralKeySet);

        Assert.True(loaded.HasPrivateKey);
        Assert.Equal(root.Thumbprint, loaded.Thumbprint);
    }

    private static DateTimeOffset Utc(DateTime value) => new(value.ToUniversalTime(), TimeSpan.Zero);
}
