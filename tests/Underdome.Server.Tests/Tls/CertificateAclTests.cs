using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Tls;

// Req: D-31, SC-13, MN-03 - ACL obbligatoria su certs\ e sui .dpapi (correzione 1 della revisione del piano 008).
// Con DPAPI LocalMachine chi legge un .dpapi ha la chiave della CA. ACL cambiate solo in %TEMP%.
[SupportedOSPlatform("windows")]
public sealed class CertificateAclTests : IDisposable
{
    private readonly TempDirectory _data = new("certacl");
    private readonly FakeLogCollector _logs = new();

    private static TlsOptions Options => new()
    {
        SubjectAlternativeNames = ["127.0.0.1"],
        PermittedSubnets = ["127.0.0.0/8"],
        PermittedDnsNames = ["localhost"],
    };

    private string CertsPath => _data.Combine("certs");

    private ServerCertificateProvider Provider(CertificateAclPolicy policy)
        => new(Options, CertsPath, new DpapiSecretProtector(), TimeProvider.System, new FakeLogger<ServerCertificateProvider>(_logs), policy);

    [Fact]
    [Trait("Req", "D-31")]
    public void FirstUse_MissingDirectory_CreatesItWithRestrictedAclAndNoInheritance()
    {
        using var provider = Provider(CertificateAclPolicy.Strict);

        provider.GetServerCertificate();

        var security = new DirectoryInfo(CertsPath).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "certs\\ non deve ereditare dalla cartella padre");
        var identities = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(r => (SecurityIdentifier)r.IdentityReference)
            .ToHashSet();
        Assert.True(identities.SetEquals(DataDirectoryAcl.AllowedIdentities()), "identita': " + string.Join(", ", identities));
        Assert.False(DataDirectoryAcl.GrantsReadToBroadGroups(CertsPath));
        Assert.All(Directory.GetFiles(CertsPath, "*.dpapi"), f => Assert.False(DataDirectoryAcl.GrantsReadToBroadGroups(f), f));
    }

    [Fact]
    [Trait("Req", "D-31")]
    public void ExistingDirectoryReadableByUsers_Strict_ThrowsBeforeGeneratingKeys()
    {
        Directory.CreateDirectory(CertsPath);
        AclHelpers.GrantUsersRead(CertsPath);
        using var provider = Provider(CertificateAclPolicy.Strict);

        var ex = Assert.Throws<TlsCertificateException>(provider.GetServerCertificate);

        Assert.Equal(TlsCertificateProblem.AclTooOpen, ex.Problem);
        Assert.Empty(Directory.GetFiles(CertsPath));
    }

    [Fact]
    [Trait("Req", "D-31")]
    public void ExistingDpapiReadableByUsers_Strict_ThrowsAndChangesNothing()
    {
        using (var first = Provider(CertificateAclPolicy.Strict))
        {
            first.GetServerCertificate();
        }

        var rootFile = Path.Combine(CertsPath, ServerCertificateProvider.RootProtectedFileName);
        AclHelpers.GrantUsersRead(rootFile);
        var before = Hashes();
        using var provider = Provider(CertificateAclPolicy.Strict);

        var ex = Assert.Throws<TlsCertificateException>(provider.GetServerCertificate);

        Assert.Equal(TlsCertificateProblem.AclTooOpen, ex.Problem);
        Assert.Equal([rootFile], ex.Data[ServerCertificateProvider.OpenPathsKey] as IReadOnlyList<string>);
        Assert.Equal(before, Hashes());
    }

    [Fact]
    [Trait("Req", "D-31")]
    public void ExistingDirectoryReadableByUsers_Development_LogsWarningAndStarts()
    {
        Directory.CreateDirectory(CertsPath);
        AclHelpers.GrantUsersRead(CertsPath);
        using var provider = Provider(new CertificateAclPolicy(RestrictAcl: false, EnforceAcl: false));

        provider.GetServerCertificate();

        var warning = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1038);
        Assert.Equal(LogLevel.Warning, warning.Level);
    }

    [Fact]
    [Trait("Req", "D-31")]
    [Trait("Req", "D-30")]
    public async Task Production_CertsReadableByUsers_HostDoesNotStartWith1037()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Production);
        var certs = Path.Combine(factory.DataDirectory, "certs");
        DataDirectoryAcl.CreateRestricted(factory.DataDirectory);
        Directory.CreateDirectory(certs);
        AclHelpers.GrantUsersRead(certs);

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records, r => r.Level == LogLevel.Critical);
        Assert.Equal(1037, record.Id.Id);
        Assert.Equal("TlsCertificateAclRejected", record.Id.Name);
        Assert.Contains(certs, record.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(ex.Records, r => r.Id.Id == 1004);
        Assert.DoesNotContain(ex.Records, r => r.Id.Id == 1002);
        Assert.Empty(Directory.GetFiles(certs));
    }

    [Fact]
    [Trait("Req", "D-31")]
    public async Task Production_AbsoluteCertificateDirectoryReadableByUsers_HostDoesNotStart()
    {
        using var outside = new TempDirectory("certs-abs");
        AclHelpers.GrantUsersRead(outside.Path);
        await using var factory = new UnderdomeServerFactory(Environments.Production)
            .WithSettings(new Dictionary<string, string?> { ["Tls:CertificateDirectory"] = outside.Path });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        Assert.Contains(ex.Records, r => r.Id.Id == 1037);
        Assert.Empty(Directory.GetFiles(outside.Path));
    }

    [Fact]
    [Trait("Req", "D-31")]
    [Trait("Req", "D-30")]
    public async Task Production_DataDirectoryReadableByUsers_HostDoesNotStartWith1012()
    {
        // D-31: il Warning 1011 del piano 007 diventa errore fuori da Development.
        await using var factory = new UnderdomeServerFactory(Environments.Production);
        Directory.CreateDirectory(factory.DataDirectory);
        AclHelpers.GrantUsersRead(factory.DataDirectory);

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        var record = Assert.Single(ex.Records, r => r.Level == LogLevel.Critical);
        Assert.Equal(1012, record.Id.Id);
        Assert.Contains(ex.Records, r => r.Id.Id == 1004);
        Assert.False(Directory.Exists(Path.Combine(factory.DataDirectory, "certs")));
    }

    [Fact]
    [Trait("Req", "D-31")]
    public async Task Development_DataDirectoryReadableByUsers_StartsWithWarning1011()
    {
        await using var factory = new UnderdomeServerFactory(Environments.Development);
        Directory.CreateDirectory(factory.DataDirectory);
        AclHelpers.GrantUsersRead(factory.DataDirectory);

        using var client = factory.CreateClient();

        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Id.Id == 1011 && r.Level == LogLevel.Warning);
    }

    private Dictionary<string, string> Hashes()
        => Directory.GetFiles(CertsPath).ToDictionary(
            f => Path.GetFileName(f),
            f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    public void Dispose() => _data.Dispose();
}
