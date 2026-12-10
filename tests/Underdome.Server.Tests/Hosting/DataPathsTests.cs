using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Server.Hosting;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Hosting;

// Req: SC-13, NF-09 - cartella dei dati e ACL (piano 007, par. 5.4, criterio 9).
// Solo cartelle temporanee dell'utente di test: mai la cartella dati di sistema.
[SupportedOSPlatform("windows")]
public sealed class DataPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "underdome-tests", "paths-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLogCollector _logs = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void EnsureCreated_MissingWithRestrictAcl_CreatesProtectedAclWithOnlyAllowedIdentities()
    {
        var target = Path.Combine(_root, "nested", "data");
        var paths = Create(target, restrictAcl: true);

        paths.EnsureCreated();

        Assert.True(Directory.Exists(target));
        var security = new DirectoryInfo(target).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "l'ACL non deve ereditare dalla cartella padre");

        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        Assert.All(rules, r => Assert.False(r.IsInherited));
        Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
        Assert.All(rules, r => Assert.Equal(FileSystemRights.FullControl, r.FileSystemRights & FileSystemRights.FullControl));

        using var current = WindowsIdentity.GetCurrent();
        var expected = new HashSet<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
            current.User!,
        };
        var actual = rules.Select(r => (SecurityIdentifier)r.IdentityReference).ToHashSet();
        Assert.True(expected.SetEquals(actual), "identita' attese: SYSTEM, Administrators, account del processo; trovate: " + string.Join(", ", actual));
        Assert.False(DataDirectoryAcl.GrantsReadToBroadGroups(target));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void EnsureCreated_MissingWithoutRestrictAcl_CreatesDirectory()
    {
        var target = Path.Combine(_root, "plain");
        var paths = Create(target, restrictAcl: false);

        paths.EnsureCreated();

        Assert.True(Directory.Exists(target));
        Assert.False(new DirectoryInfo(target).GetAccessControl().AreAccessRulesProtected);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-31")]
    public void EnsureCreated_DevelopmentExistingReadableByUsers_LogsWarningAndKeepsAcl()
    {
        var target = CreateReadableByUsers("open-dev");
        var paths = Create(target, restrictAcl: true, TestHostEnvironment.Development);

        paths.EnsureCreated();

        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1011);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.True(DataDirectoryAcl.GrantsReadToBroadGroups(target), "l'ACL esistente non va modificata");
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "D-31")]
    public void EnsureCreated_ProductionExistingReadableByUsers_LogsCriticalAndThrows()
    {
        // D-31: fuori da Development il Warning 1011 del piano 007 diventa errore (Critical 1012).
        var target = CreateReadableByUsers("open-prod");
        var paths = Create(target, restrictAcl: true, TestHostEnvironment.Production);

        Assert.Throws<DataDirectoryAclException>(paths.EnsureCreated);

        var record = Assert.Single(_logs.GetSnapshot(), r => r.Id.Id == 1012);
        Assert.Equal(LogLevel.Critical, record.Level);
        Assert.Equal("DataDirectoryAclRejected", record.Id.Name);
        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Id.Id == 1011);
        Assert.True(DataDirectoryAcl.GrantsReadToBroadGroups(target), "l'ACL esistente non va modificata");
    }

    [Fact]
    [Trait("Req", "D-31")]
    public void GrantsReadToBroadGroups_FileReadableByUsers_IsTrue()
    {
        DataDirectoryAcl.CreateRestricted(_root);
        var file = Path.Combine(_root, "segreto.dpapi");
        File.WriteAllBytes(file, [1, 2, 3]);
        Assert.False(DataDirectoryAcl.GrantsReadToBroadGroups(file));

        AclHelpers.GrantUsersRead(file);

        Assert.True(DataDirectoryAcl.GrantsReadToBroadGroups(file));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void EnsureCreated_ExistingRestricted_LogsNoWarning()
    {
        var target = Path.Combine(_root, "closed");
        Create(target, restrictAcl: true).EnsureCreated();
        _logs.Clear();

        Create(target, restrictAcl: true).EnsureCreated();

        Assert.DoesNotContain(_logs.GetSnapshot(), r => r.Level >= LogLevel.Warning);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Resolve_RelativeAndAbsolute_ResolvesAgainstRoot()
    {
        var paths = Create(Path.Combine(_root, "data"), restrictAcl: false);
        var absolute = Path.Combine(_root, "altrove", "x.db");

        Assert.Equal(Path.Combine(_root, "data", "db", "underdome.db"), paths.Resolve(Path.Combine("db", "underdome.db")));
        Assert.Equal(absolute, paths.Resolve(absolute));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("relativa", false)]
    [InlineData("%UNDERDOME_VARIABILE_INESISTENTE%\\x", false)]
    [InlineData("%TEMP%\\x", true)]
    [InlineData("C:\\Dati\\Server", true)]
    [Trait("Req", "NF-09")]
    public void HasAbsoluteDataDirectory_Path_ValidatesAfterExpansion(string value, bool expected)
    {
        Assert.Equal(expected, StorageOptions.HasAbsoluteDataDirectory(new StorageOptions { DataDirectory = value }));
    }

    private string CreateReadableByUsers(string name)
    {
        var target = Path.Combine(_root, name);
        Directory.CreateDirectory(target);
        AclHelpers.GrantUsersRead(target);
        return target;
    }

    private DataPaths Create(string directory, bool restrictAcl, TestHostEnvironment? environment = null)
        => new(
            Options.Create(new StorageOptions { DataDirectory = directory, RestrictAcl = restrictAcl }),
            environment ?? TestHostEnvironment.Production,
            new FakeLogger<DataPaths>(_logs));
}
