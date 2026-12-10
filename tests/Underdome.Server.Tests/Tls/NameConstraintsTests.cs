using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: D-32, SC-13, D-24 - estensione NameConstraints critica sulla CA (correzione 2 della revisione del piano 008).
// Le catene si costruiscono con CustomRootTrust, come fara' l'agente: nessun archivio di Windows.
public sealed class NameConstraintsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);

    private readonly TlsOptions _options = new()
    {
        SubjectAlternativeNames = ["192.168.1.10", "tablet-sala"],
        PermittedSubnets = ["192.168.1.0/24"],
        PermittedDnsNames = ["tablet-sala"],
    };

    private readonly TempDirectory _directory = new("constraints");

    private CertificateFactory Factory => new(new FixedTimeProvider(Now), _options);

    [Fact]
    [Trait("Req", "D-32")]
    public void CreateRoot_WithConfiguredConstraints_HasCriticalNameConstraintsWithPermittedSubtrees()
    {
        using var root = Factory.CreateRoot("Underdome LAN Server CA");

        var extension = root.Extensions[PermittedNames.ExtensionOid];
        Assert.NotNull(extension);
        Assert.True(extension.Critical);

        var read = PermittedNames.Read(root);
        Assert.Equal([IPNetwork.Parse("192.168.1.0/24")], read.Subnets);
        Assert.Equal(["tablet-sala"], read.DnsNames);
        Assert.True(read.SetEquals(PermittedNames.FromOptions(_options)));
    }

    [Fact]
    [Trait("Req", "D-32")]
    public void ToExtension_Der_MatchesRfc5280Encoding()
    {
        var names = new PermittedNames([IPNetwork.Parse("192.168.1.0/24")], ["tablet-sala"]);

        var der = names.ToExtension().RawData;

        // SEQUENCE { [0] { SEQUENCE { [7] C0A80100 FFFFFF00 } SEQUENCE { [2] "tablet-sala" } } }
        var expected = Convert.FromHexString(
            "301D" + "A01B" + "300A" + "8708C0A80100FFFFFF00" + "300D" + "820B" + Convert.ToHexString("tablet-sala"u8));
        Assert.Equal(expected, der);
    }

    [Fact]
    [Trait("Req", "D-32")]
    public void CreateRoot_WithoutConstraints_HasNoExtension()
    {
        var factory = new CertificateFactory(new FixedTimeProvider(Now), new TlsOptions { SubjectAlternativeNames = ["127.0.0.1"] });
        using var root = factory.CreateRoot("Underdome LAN Server CA");

        Assert.Null(root.Extensions[PermittedNames.ExtensionOid]);
        Assert.True(PermittedNames.Read(root).IsEmpty);
    }

    [Fact]
    [Trait("Req", "D-32")]
    [Trait("Req", "SC-13")]
    public void Chain_ServerInsideConstraints_IsAccepted()
    {
        var factory = Factory;
        using var root = factory.CreateRoot("Underdome LAN Server CA");
        using var server = factory.CreateServer(root, SubjectAlternativeNames.FromConfiguration(["192.168.1.10", "tablet-sala"]));

        var (built, status) = BuildChain(root, server);

        Assert.True(built, "catena rifiutata: " + string.Join(", ", status));
    }

    public static TheoryData<string> OutsideConstraints => new()
    {
        "192.168.2.10",
        "10.0.0.1",
        "www.example.com",
        "tablet-sala.example.com",
    };

    [Theory]
    [MemberData(nameof(OutsideConstraints))]
    [Trait("Req", "D-32")]
    [Trait("Req", "SC-13")]
    public void Chain_ServerOutsideConstraints_IsRejected(string san)
    {
        // Chi ruba la chiave della CA puo' firmare cio' che vuole: la catena deve rifiutarlo comunque.
        var factory = Factory;
        using var root = factory.CreateRoot("Underdome LAN Server CA");
        using var server = factory.CreateServer(root, SubjectAlternativeNames.FromConfiguration([san]));

        var (built, status) = BuildChain(root, server);

        Assert.False(built, $"il certificato per {san} fuori dai vincoli e' stato accettato");
        Assert.Contains(status, s => s is X509ChainStatusFlags.HasNotPermittedNameConstraint
            or X509ChainStatusFlags.HasExcludedNameConstraint
            or X509ChainStatusFlags.HasNotDefinedNameConstraint
            or X509ChainStatusFlags.HasNotSupportedNameConstraint);
    }

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.200", true)]
    [InlineData("192.168.1.0/24", "192.168.2.1", false)]
    [InlineData("fd00::/8", "fd12::1", true)]
    [InlineData("192.168.1.0/24", "fd12::1", false)]
    [Trait("Req", "D-32")]
    public void Permits_Address_FollowsSubnet(string subnet, string address, bool expected)
    {
        var names = new PermittedNames([IPNetwork.Parse(subnet)], []);

        Assert.Equal(expected, names.Permits(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("tablet-sala", "tablet-sala", true)]
    [InlineData("tablet-sala", "TABLET-SALA", true)]
    [InlineData("sala.lan", "tablet.sala.lan", true)]
    [InlineData("sala.lan", "tabletsala.lan", false)]
    [InlineData("tablet-sala", "altro", false)]
    [Trait("Req", "D-32")]
    public void Permits_DnsName_MatchesNameAndSubdomains(string constraint, string name, bool expected)
    {
        var names = new PermittedNames([], [constraint]);

        Assert.Equal(expected, names.Permits(name));
    }

    [Fact]
    [Trait("Req", "D-32")]
    [Trait("Req", "SC-13")]
    public void Provider_ExistingRootWithoutConstraints_ThrowsMismatchAndChangesNothing()
    {
        // CA creata prima dei vincoli (piano 008 originale), poi la configurazione li aggiunge.
        var unconstrained = new TlsOptions { SubjectAlternativeNames = ["192.168.1.10", "tablet-sala"] };
        using (var first = Provider(unconstrained))
        {
            first.GetServerCertificate();
        }

        var before = Hashes();
        using var provider = Provider(_options);

        var ex = Assert.Throws<TlsCertificateException>(provider.GetServerCertificate);

        Assert.Equal(TlsCertificateProblem.RootConstraintsMismatch, ex.Problem);
        Assert.Contains("nessun vincolo", ex.Message, StringComparison.Ordinal);
        Assert.Contains("192.168.1.0/24", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, Hashes());
    }

    [Fact]
    [Trait("Req", "D-32")]
    public void Provider_ExistingRootWithDifferentConstraints_ThrowsMismatch()
    {
        using (var first = Provider(_options))
        {
            first.GetServerCertificate();
        }

        var changed = new TlsOptions
        {
            SubjectAlternativeNames = ["192.168.1.10", "tablet-sala"],
            PermittedSubnets = ["192.168.0.0/16"],
            PermittedDnsNames = ["tablet-sala"],
        };
        var before = Hashes();
        using var provider = Provider(changed);

        var ex = Assert.Throws<TlsCertificateException>(provider.GetServerCertificate);

        Assert.Equal(TlsCertificateProblem.RootConstraintsMismatch, ex.Problem);
        Assert.Equal(before, Hashes());
    }

    [Fact]
    [Trait("Req", "D-32")]
    public void Provider_SameConstraintsInDifferentOrderAndCase_ReusesRoot()
    {
        var two = new TlsOptions
        {
            SubjectAlternativeNames = ["192.168.1.10", "tablet-sala"],
            PermittedSubnets = ["192.168.1.0/24", "10.0.0.0/8"],
            PermittedDnsNames = ["tablet-sala", "sala.lan"],
        };
        string thumbprint;
        using (var first = Provider(two))
        {
            thumbprint = CertificateFactory.Sha256Thumbprint(first.GetRootCertificate());
        }

        var reordered = new TlsOptions
        {
            SubjectAlternativeNames = ["192.168.1.10", "tablet-sala"],
            PermittedSubnets = ["10.0.0.0/8", "192.168.1.0/24"],
            PermittedDnsNames = ["SALA.LAN", "tablet-sala"],
        };
        using var provider = Provider(reordered);

        Assert.Equal(thumbprint, CertificateFactory.Sha256Thumbprint(provider.GetRootCertificate()));
    }

    private ServerCertificateProvider Provider(TlsOptions options)
        => new(options, _directory.Path, new DpapiSecretProtector(), new FixedTimeProvider(DateTimeOffset.UtcNow), new FakeLogger<ServerCertificateProvider>());

    private Dictionary<string, string> Hashes()
        => Directory.GetFiles(_directory.Path).ToDictionary(
            f => Path.GetFileName(f),
            f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private static (bool Built, List<X509ChainStatusFlags> Status) BuildChain(X509Certificate2 root, X509Certificate2 server)
    {
        using var publicRoot = X509CertificateLoader.LoadCertificate(root.RawData);
        using var publicServer = X509CertificateLoader.LoadCertificate(server.RawData);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(publicRoot);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationTime = Now.UtcDateTime;
        var built = chain.Build(publicServer);
        var status = chain.ChainElements.SelectMany(e => e.ChainElementStatus).Select(s => s.Status)
            .Concat(chain.ChainStatus.Select(s => s.Status))
            .ToList();
        return (built, status);
    }

    public void Dispose() => _directory.Dispose();
}
