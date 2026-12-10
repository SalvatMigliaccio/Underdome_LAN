using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Underdome.Tools.FakeAgent;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13 - pinning della CA (anche con errors == None) e validazione argomenti di tools/Underdome.FakeAgent (piano 010).
public sealed class FakeAgentToolTests
{
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";
    private const string ClientAuthOid = "1.3.6.1.5.5.7.3.2";

    [Fact]
    [Trait("Req", "SC-13")]
    public void CertificateTrust_PinnedCa_AcceptsOnlyLeafSignedByPinnedCaEvenWhenErrorsIsNone()
    {
        using var temp = new TempDirectory("fake-agent-trust");
        using var pinnedCa = CreateCa("CN=Underdome Pinned CA");
        using var otherCa = CreateCa("CN=Other Trusted CA");
        using var validLeaf = CreateLeaf("CN=server.lan", pinnedCa, ServerAuthOid);
        using var otherLeaf = CreateLeaf("CN=server.lan", otherCa, ServerAuthOid);
        using var wrongEkuLeaf = CreateLeaf("CN=server.lan", pinnedCa, ClientAuthOid);

        var caPath = Path.Combine(temp.Path, "root.cer");
        File.WriteAllBytes(caPath, pinnedCa.Export(X509ContentType.Cert));

        var options = FakeAgentOptions.Parse(["--server", "https://192.168.1.10:5443", "--code", "ABCD-EFGH", "--ca", caPath]);
        using var trust = CertificateTrust.Create(options);

        // Foglia firmata dalla CA fissata: accettata sia con RemoteCertificateChainErrors sia con None.
        Assert.True(trust.Validate(validLeaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(trust.Validate(validLeaf, null, SslPolicyErrors.None));

        // Foglia firmata da un'altra CA: rifiutata ANCHE se il sistema riporta SslPolicyErrors.None.
        Assert.False(trust.Validate(otherLeaf, null, SslPolicyErrors.None));
        Assert.False(trust.Validate(otherLeaf, null, SslPolicyErrors.RemoteCertificateChainErrors));

        // Nome/IP non corrispondente o certificato assente: sempre rifiutato.
        Assert.False(trust.Validate(validLeaf, null, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(trust.Validate(validLeaf, null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(trust.Validate(null, null, SslPolicyErrors.None));

        // Certificato senza EKU serverAuth: rifiutato.
        Assert.False(trust.Validate(wrongEkuLeaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void CertificateTrust_DevAndDefaultModes_EnforceExpectedPolicy()
    {
        using var ca = CreateCa("CN=Dev CA");
        using var leaf = CreateLeaf("CN=localhost", ca, ServerAuthOid);

        var devOptions = FakeAgentOptions.Parse(["--server", "https://localhost:5443", "--code", "ABCD-EFGH", "--trust-dev-certificate"]);
        using (var devTrust = CertificateTrust.Create(devOptions))
        {
            Assert.True(devTrust.Validate(leaf, null, SslPolicyErrors.None));
            Assert.True(devTrust.Validate(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(devTrust.Validate(leaf, null, SslPolicyErrors.RemoteCertificateNameMismatch));
            Assert.False(devTrust.Validate(null, null, SslPolicyErrors.RemoteCertificateChainErrors));
        }

        var defaultOptions = FakeAgentOptions.Parse(["--server", "https://192.168.1.10:5443", "--code", "ABCD-EFGH"]);
        using (var defaultTrust = CertificateTrust.Create(defaultOptions))
        {
            Assert.True(defaultTrust.Validate(leaf, null, SslPolicyErrors.None));
            Assert.False(defaultTrust.Validate(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(defaultTrust.Validate(leaf, null, SslPolicyErrors.RemoteCertificateNameMismatch));
        }
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("not-a-uri")]
    [InlineData("/relative/path")]
    [InlineData("http://localhost:5443")]
    [InlineData("https://")]
    public void FakeAgentOptions_InvalidOrNonHttpsServer_ThrowsArgumentException(string server)
    {
        Assert.Throws<ArgumentException>(() => FakeAgentOptions.Parse(["--server", server, "--code", "ABCD-EFGH"]));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void FakeAgentOptions_TrustDevCertificateOutsideLoopbackOrWithCa_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            FakeAgentOptions.Parse(["--server", "https://192.168.1.10:5443", "--code", "ABCD-EFGH", "--trust-dev-certificate"]));
        Assert.Throws<ArgumentException>(() =>
            FakeAgentOptions.Parse(["--server", "https://localhost:5443", "--code", "ABCD-EFGH", "--trust-dev-certificate", "--ca", "root.cer"]));
    }

    private static X509Certificate2 CreateCa(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    private static X509Certificate2 CreateLeaf(string subject, X509Certificate2 issuer, string ekuOid)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ekuOid)], false));
        var now = DateTimeOffset.UtcNow;
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        return request.Create(issuer, now.AddDays(-1), now.AddDays(10), serial);
    }
}
