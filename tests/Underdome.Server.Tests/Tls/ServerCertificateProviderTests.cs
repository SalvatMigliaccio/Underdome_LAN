using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: D-24, SC-13, MN-03 - generazione, riuso, rinnovo e rifiuto dei certificati (piano 008, criteri 1, 4, 5, 6, 10).
public sealed class ServerCertificateProviderTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);
    private static readonly string[] AllFiles =
    [
        ServerCertificateProvider.RootProtectedFileName,
        ServerCertificateProvider.ServerProtectedFileName,
        ServerCertificateProvider.RootCertificateFileName,
        ServerCertificateProvider.RootThumbprintFileName,
    ];

    private readonly TempDirectory _directory = new("certs");
    private readonly DpapiSecretProtector _protector = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly FakeLogCollector _logs = new();

    private static TlsOptions Options(params string[] sans) => new()
    {
        SubjectAlternativeNames = sans.Length == 0 ? ["192.168.1.10", "tablet-sala"] : sans,
    };

    private ServerCertificateProvider CreateProvider(TlsOptions? options = null)
        => new(options ?? Options(), _directory.Path, _protector, _time, new FakeLogger<ServerCertificateProvider>(_logs));

    private string PathOf(string file) => _directory.Combine(file);

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "MN-03")]
    public void FirstUse_EmptyDirectory_CreatesFourFilesAndProtectedFilesAreNotPfx()
    {
        using var provider = CreateProvider();

        var server = provider.GetServerCertificate();

        Assert.True(server.HasPrivateKey);
        Assert.All(AllFiles, f => Assert.True(File.Exists(PathOf(f)), f));
        Assert.Equal(AllFiles.Length, Directory.GetFiles(_directory.Path).Length);

        // I .dpapi non si leggono come PFX senza DPAPI.
        Assert.ThrowsAny<CryptographicException>(() =>
            X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(PathOf(ServerCertificateProvider.ServerProtectedFileName)), null));
        Assert.ThrowsAny<CryptographicException>(() =>
            X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(PathOf(ServerCertificateProvider.RootProtectedFileName)), null));

        // root.cer e' la CA pubblica, senza chiave; il file .txt contiene la sua impronta SHA-256.
        using var rootCer = X509CertificateLoader.LoadCertificateFromFile(PathOf(ServerCertificateProvider.RootCertificateFileName));
        Assert.False(rootCer.HasPrivateKey);
        Assert.Equal(server.Issuer, rootCer.Subject);
        Assert.Equal(
            rootCer.GetCertHashString(HashAlgorithmName.SHA256),
            File.ReadAllText(PathOf(ServerCertificateProvider.RootThumbprintFileName)));
        Assert.Matches("^[0-9A-F]{64}$", File.ReadAllText(PathOf(ServerCertificateProvider.RootThumbprintFileName)));

        // Warning con l'impronta della CA (D-24): va installata e fissata negli agenti.
        var warning = Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsRootGenerated");
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(rootCer.GetCertHashString(HashAlgorithmName.SHA256), warning.Message, StringComparison.Ordinal);
        Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsCertificatesReady" && r.Level == LogLevel.Information);
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void SecondStart_SameDirectory_ReusesSameCertificates()
    {
        string rootThumbprint;
        string serverThumbprint;
        using (var first = CreateProvider())
        {
            serverThumbprint = CertificateFactory.Sha256Thumbprint(first.GetServerCertificate());
            rootThumbprint = CertificateFactory.Sha256Thumbprint(first.GetRootCertificate());
        }

        var before = Hashes();
        using var second = CreateProvider();

        Assert.Equal(serverThumbprint, CertificateFactory.Sha256Thumbprint(second.GetServerCertificate()));
        Assert.Equal(rootThumbprint, CertificateFactory.Sha256Thumbprint(second.GetRootCertificate()));
        Assert.Equal(before, Hashes());
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Id.Name is "TlsServerCertificateRenewed" or "TlsPublicRootRewritten");
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_ServerCertificateExpiringWithin60Days_RenewsServerKeepsRoot()
    {
        var (rootThumbprint, serverThumbprint, notAfter) = FirstStart();
        var rootFile = Hash(ServerCertificateProvider.RootProtectedFileName);

        _time.SetUtcNow(notAfter - TimeSpan.FromDays(59));
        using var provider = CreateProvider();
        var renewed = provider.GetServerCertificate();

        Assert.NotEqual(serverThumbprint, CertificateFactory.Sha256Thumbprint(renewed));
        Assert.Equal(rootThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetRootCertificate()));
        Assert.Equal(rootFile, Hash(ServerCertificateProvider.RootProtectedFileName));
        Assert.True(Utc(renewed.NotAfter) > notAfter);
        Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsServerCertificateRenewed");
        Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsRootGenerated"); // solo quella del primo avvio
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_ServerCertificateValidForMoreThan60Days_IsNotRenewed()
    {
        var (_, serverThumbprint, notAfter) = FirstStart();

        _time.SetUtcNow(notAfter - TimeSpan.FromDays(61));
        using var provider = CreateProvider();

        Assert.Equal(serverThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetServerCertificate()));
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_ServerCertificateExpired_RenewsServerKeepsRoot()
    {
        var (rootThumbprint, serverThumbprint, notAfter) = FirstStart();

        _time.SetUtcNow(notAfter + TimeSpan.FromDays(1));
        using var provider = CreateProvider();

        Assert.NotEqual(serverThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetServerCertificate()));
        Assert.Equal(rootThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetRootCertificate()));
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_SansChanged_RenewsServerWithNewSansKeepsRoot()
    {
        var (rootThumbprint, serverThumbprint, _) = FirstStart();

        using var provider = CreateProvider(Options("192.168.1.20", "tablet-sala"));
        var renewed = provider.GetServerCertificate();

        Assert.NotEqual(serverThumbprint, CertificateFactory.Sha256Thumbprint(renewed));
        Assert.Equal(rootThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetRootCertificate()));
        var sans = ServerCertificateProvider.ReadSubjectAlternativeNames(renewed);
        Assert.Equal(["192.168.1.20"], sans.IpAddresses.Select(ip => ip.ToString()));
        Assert.Equal(["tablet-sala"], sans.DnsNames);
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_SameSansDifferentOrderAndCase_IsNotRenewed()
    {
        var (_, serverThumbprint, _) = FirstStart();

        using var provider = CreateProvider(Options("TABLET-SALA", "192.168.1.10"));

        Assert.Equal(serverThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetServerCertificate()));
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_ServerFileMissing_RegeneratesOnlyServer()
    {
        var (rootThumbprint, _, _) = FirstStart();
        File.Delete(PathOf(ServerCertificateProvider.ServerProtectedFileName));

        using var provider = CreateProvider();
        provider.GetServerCertificate();

        Assert.Equal(rootThumbprint, CertificateFactory.Sha256Thumbprint(provider.GetRootCertificate()));
        Assert.True(File.Exists(PathOf(ServerCertificateProvider.ServerProtectedFileName)));
    }

    [Fact]
    [Trait("Req", "D-24")]
    public void Restart_PublicRootFilesMissing_RewritesThemFromProtectedRoot()
    {
        var (rootThumbprint, _, _) = FirstStart();
        File.Delete(PathOf(ServerCertificateProvider.RootCertificateFileName));
        File.WriteAllText(PathOf(ServerCertificateProvider.RootThumbprintFileName), "00");

        using var provider = CreateProvider();
        provider.GetServerCertificate();

        Assert.Equal(rootThumbprint, File.ReadAllText(PathOf(ServerCertificateProvider.RootThumbprintFileName)));
        using var rootCer = X509CertificateLoader.LoadCertificateFromFile(PathOf(ServerCertificateProvider.RootCertificateFileName));
        Assert.Equal(rootThumbprint, rootCer.GetCertHashString(HashAlgorithmName.SHA256));
        Assert.Equal(2, _logs.GetSnapshot().Count(r => r.Id.Name == "TlsPublicRootRewritten"));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Restart_OneByteChangedInServerFile_ThrowsAndChangesNothing()
    {
        FirstStart();
        var path = PathOf(ServerCertificateProvider.ServerProtectedFileName);
        var bytes = File.ReadAllBytes(path);
        bytes[bytes.Length / 2] ^= 0x01;
        File.WriteAllBytes(path, bytes);
        var before = Hashes();

        using var provider = CreateProvider();

        var ex = Assert.Throws<TlsCertificateException>(() => provider.GetServerCertificate());
        Assert.Contains(ServerCertificateProvider.ServerProtectedFileName, ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, Hashes());
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Restart_RootFileReplacedByRandomBytes_ThrowsAndChangesNothing()
    {
        FirstStart();
        File.WriteAllBytes(PathOf(ServerCertificateProvider.RootProtectedFileName), RandomNumberGenerator.GetBytes(600));
        var before = Hashes();

        using var provider = CreateProvider();

        var ex = Assert.Throws<TlsCertificateException>(() => provider.GetServerCertificate());
        Assert.Contains(ServerCertificateProvider.RootProtectedFileName, ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, Hashes());
        Assert.Single(_logs.GetSnapshot(), r => r.Id.Name == "TlsRootGenerated"); // solo quella del primo avvio
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Restart_FilesSwappedBetweenPurposes_Throws()
    {
        // Un file cifrato con lo scopo della CA non si decifra come certificato del server (entropia diversa).
        FirstStart();
        File.Copy(PathOf(ServerCertificateProvider.RootProtectedFileName), PathOf(ServerCertificateProvider.ServerProtectedFileName), overwrite: true);

        using var provider = CreateProvider();

        Assert.Throws<TlsCertificateException>(() => provider.GetServerCertificate());
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void Restart_ServerSignedByAnotherRoot_Throws()
    {
        FirstStart();
        using (var other = new TempDirectory("certs-other"))
        using (var foreign = new ServerCertificateProvider(Options(), other.Path, _protector, _time, new FakeLogger<ServerCertificateProvider>()))
        {
            foreign.GetServerCertificate();
            File.Copy(Path.Combine(other.Path, ServerCertificateProvider.ServerProtectedFileName), PathOf(ServerCertificateProvider.ServerProtectedFileName), overwrite: true);
        }

        var before = Hashes();
        using var provider = CreateProvider();

        Assert.Throws<TlsCertificateException>(() => provider.GetServerCertificate());
        Assert.Equal(before, Hashes());
    }

    [Theory]
    [InlineData(ServerCertificateProvider.ServerProtectedFileName)]
    [InlineData(ServerCertificateProvider.RootCertificateFileName)]
    [InlineData(ServerCertificateProvider.RootThumbprintFileName)]
    [Trait("Req", "SC-13")]
    public void Restart_RootMissingButOtherFilesPresent_ThrowsAndDoesNotGenerateNewRoot(string leftover)
    {
        FirstStart();
        foreach (var file in AllFiles.Where(f => f != leftover))
        {
            File.Delete(PathOf(file));
        }

        using var provider = CreateProvider();

        Assert.Throws<TlsCertificateException>(() => provider.GetServerCertificate());
        Assert.Equal([PathOf(leftover)], Directory.GetFiles(_directory.Path));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "MN-03")]
    public void FirstUse_Logs_ContainNoPrivateKeyOrPfxBytes()
    {
        using var provider = CreateProvider();
        var server = provider.GetServerCertificate();

        var pfxBase64 = Convert.ToBase64String(server.Export(X509ContentType.Cert)); // controllo di formato: nessun blob nei log
        var keyBase64 = Convert.ToBase64String(server.GetECDsaPublicKey()!.ExportSubjectPublicKeyInfo());
        var protectedBase64 = Convert.ToBase64String(File.ReadAllBytes(PathOf(ServerCertificateProvider.ServerProtectedFileName)))[..32];

        var records = _logs.GetSnapshot();
        Assert.NotEmpty(records);
        foreach (var text in records.SelectMany(r => new[] { r.Message, r.Exception?.ToString() ?? string.Empty }
                     .Concat(r.StructuredState?.Select(kv => kv.Value ?? string.Empty) ?? [])))
        {
            Assert.DoesNotContain("PRIVATE KEY", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BEGIN", text, StringComparison.Ordinal);
            Assert.DoesNotContain(pfxBase64[..32], text, StringComparison.Ordinal);
            Assert.DoesNotContain(keyBase64[..32], text, StringComparison.Ordinal);
            Assert.DoesNotContain(protectedBase64, text, StringComparison.Ordinal);
        }
    }

    private (string Root, string Server, DateTimeOffset NotAfter) FirstStart()
    {
        using var provider = CreateProvider();
        var server = provider.GetServerCertificate();
        return (
            CertificateFactory.Sha256Thumbprint(provider.GetRootCertificate()),
            CertificateFactory.Sha256Thumbprint(server),
            Utc(server.NotAfter));
    }

    private string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PathOf(file))));

    private Dictionary<string, string> Hashes()
        => Directory.GetFiles(_directory.Path).ToDictionary(f => Path.GetFileName(f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private static DateTimeOffset Utc(DateTime value) => new(value.ToUniversalTime(), TimeSpan.Zero);

    public void Dispose() => _directory.Dispose();
}
