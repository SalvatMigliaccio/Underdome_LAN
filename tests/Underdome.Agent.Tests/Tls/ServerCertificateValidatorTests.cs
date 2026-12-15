using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Underdome.Agent.Tests.Support;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Tests.Tls;

// Req: SC-13 - piano 036, criterio 7.
public sealed class ServerCertificateValidatorTests
{
    private const string Host = "underdome-server.test";

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_LeafFromPinnedCa_Accepted()
    {
        using var ca = TestCertificates.CreateCa();
        using var leaf = TestCertificates.CreateServer(ca, Host, "192.168.1.10");
        using var validator = new ServerCertificateValidator(X509CertificateLoader.LoadCertificate(ca.RawData), Host, trustDevelopmentCertificate: false);

        Assert.True(validator.Validate(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_IpAddressInSan_Accepted()
    {
        using var ca = TestCertificates.CreateCa();
        using var leaf = TestCertificates.CreateServer(ca, Host, "192.168.1.10");
        using var validator = new ServerCertificateValidator(X509CertificateLoader.LoadCertificate(ca.RawData), "192.168.1.10", trustDevelopmentCertificate: false);

        Assert.True(validator.Validate(leaf, null, SslPolicyErrors.None));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_SameLeafSignedByOtherCa_Rejected()
    {
        using var pinned = TestCertificates.CreateCa("Pinned CA");
        using var other = TestCertificates.CreateCa("Other CA");
        using var leaf = TestCertificates.CreateServer(other, Host);
        using var validator = new ServerCertificateValidator(X509CertificateLoader.LoadCertificate(pinned.RawData), Host, trustDevelopmentCertificate: false);

        // Anche se Windows si fidasse dell'altra CA (errors == None), vale solo la CA fissata.
        Assert.False(validator.Validate(leaf, null, SslPolicyErrors.None));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_WrongName_Rejected()
    {
        using var ca = TestCertificates.CreateCa();
        using var leaf = TestCertificates.CreateServer(ca, "other-host.test");
        using var validator = new ServerCertificateValidator(X509CertificateLoader.LoadCertificate(ca.RawData), Host, trustDevelopmentCertificate: false);

        Assert.False(validator.Validate(leaf, null, SslPolicyErrors.None));
        Assert.False(validator.Validate(leaf, null, SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_DevelopmentCertificateWithRemoteHost_Rejected()
    {
        using var ca = TestCertificates.CreateCa("Dev");
        using var leaf = TestCertificates.CreateServer(ca, "192.168.1.10");
        using var validator = new ServerCertificateValidator(null, "192.168.1.10", trustDevelopmentCertificate: true);

        Assert.False(validator.Validate(leaf, null, SslPolicyErrors.None));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Validate_DevelopmentCertificateOnLoopback_Accepted()
    {
        using var ca = TestCertificates.CreateCa("Dev");
        using var leaf = TestCertificates.CreateServer(ca, "localhost");
        using var validator = new ServerCertificateValidator(null, "localhost", trustDevelopmentCertificate: true);

        Assert.True(validator.Validate(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void LoadPinnedCa_FingerprintMismatch_Throws()
    {
        using var temp = new TempDirectory("tls");
        using var ca = TestCertificates.CreateCa();
        var file = temp.Combine("root.cer");
        File.WriteAllBytes(file, ca.RawData);

        Assert.Throws<CaFingerprintMismatchException>(() => ServerCertificateValidator.LoadPinnedCa(file, new string('C', 64)));
        using var loaded = ServerCertificateValidator.LoadPinnedCa(file, TestCertificates.Sha256(ca).ToLowerInvariant());
        Assert.Equal(ca.RawData, loaded.RawData);
    }
}
