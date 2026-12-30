using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Storage;

// Req: SC-01, SC-07, D-31, Q70 - piano 052, par. 5.1-5.2, criteri 1, 2, 4 e 7. Solo cartelle temporanee, mai %ProgramData%.
public sealed class ProtectedDirectoriesTests : IDisposable
{
    private static readonly SecurityIdentifier Client = new("S-1-5-21-1000000001-1000000002-1000000003-1001");
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private static readonly SecurityIdentifier[] BroadGroups =
    [
        new(WellKnownSidType.BuiltinUsersSid, null),
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.InteractiveSid, null),
        new(WellKnownSidType.CreatorOwnerSid, null),
    ];

    private readonly TempDirectory _temp = new("protected-dirs");
    private readonly FakeFileSystemSecurity _fs = new();
    private readonly FakeAclInspector _acl = new();
    private readonly FakeLogger<ProtectedDirectories> _logger = new();

    public void Dispose() => _temp.Dispose();

    private string Root => _temp.Combine("Underdome");

    private string Agent => Path.Combine(Root, "Agent");

    private string Cache => Path.Combine(Root, "Cache");

    private string Media => Path.Combine(Cache, "media");

    private ProtectedDirectories Create(AgentSessionMode mode = AgentSessionMode.Wts) => new(
        Options.Create(new AgentOptions { SessionMode = mode, DataDirectory = Agent, CacheDirectory = Cache, ClientUserName = "Cliente" }),
        _fs,
        _acl,
        new FakeAccounts(Client),
        _logger);

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-07")]
    public void RootMissing_CreatesTopDownProtected_NoParentCreated()
    {
        var directories = Create();

        directories.PrepareDataDirectories();
        Assert.True(directories.PrepareCacheDirectories(Client));

        Assert.Equal(
            ["create:" + Root, "create:" + Agent, "create:" + Cache, "create:" + Media],
            _fs.Calls);
        AssertAcl(_fs.Applied[Root], clientInherited: false);
        AssertAcl(_fs.Applied[Agent], clientInherited: null);
        AssertAcl(_fs.Applied[Cache], clientInherited: false);
        AssertAcl(_fs.Applied[Media], clientInherited: true);
    }

    public static TheoryData<string, string> UnsafeDataCases => new()
    {
        { "root", UnsafeDirectoryReason.ReparsePoint },
        { "root", UnsafeDirectoryReason.UntrustedOwner },
        { "agent", UnsafeDirectoryReason.ReparsePoint },
        { "agent", UnsafeDirectoryReason.UntrustedOwner },
    };

    [Theory]
    [MemberData(nameof(UnsafeDataCases))]
    [Trait("Req", "SC-01")]
    [Trait("Req", "D-31")]
    public void UnsafeRootOrAgent_ExitCode3_NoChanges(string which, string reason)
    {
        Directory.CreateDirectory(Root);
        var target = which == "root" ? Root : Agent;
        if (which == "agent")
        {
            Directory.CreateDirectory(Agent);
        }

        if (reason == UnsafeDirectoryReason.ReparsePoint)
        {
            _fs.ReparsePoints.Add(target);
        }
        else
        {
            _fs.Owners[target] = Client;
        }

        _fs.Mismatched.Add(Root);
        _fs.Mismatched.Add(Agent);

        var ex = Assert.Throws<AgentStartupException>(() => Create().PrepareDataDirectories());

        Assert.Equal(AgentExitCodes.InvalidConfiguration, ex.ExitCode);
        var record = Assert.Single(_logger.Collector.GetSnapshot(), r => r.Id.Id == 1013);
        Assert.Contains(reason, record.Message, StringComparison.Ordinal);
        Assert.Contains(target, record.Message, StringComparison.OrdinalIgnoreCase);

        // Tutte le cartelle si verificano prima di qualunque modifica: nessuna creazione, nessuna ACL.
        Assert.Empty(_fs.Calls);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void ExistingSafe_AclReappliedOnlyIfDifferent()
    {
        Directory.CreateDirectory(Agent);
        Directory.CreateDirectory(Media);
        var directories = Create();

        directories.PrepareDataDirectories();
        Assert.True(directories.PrepareCacheDirectories(Client));
        Assert.Empty(_fs.Calls);

        _fs.Mismatched.Add(Root);
        _fs.Mismatched.Add(Media);
        directories.PrepareDataDirectories();
        Assert.True(directories.PrepareCacheDirectories(Client));
        Assert.Equal(["apply:" + Root, "apply:" + Media], _fs.Calls);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-13")]
    public void ExistingAgentOpenToBroadGroups_ExitCode3WithoutRepair()
    {
        Directory.CreateDirectory(Agent);
        _fs.Mismatched.Add(Agent);
        _acl.BroadPaths.Add(FakeFileSystemSecurity.Key(Agent));

        var ex = Assert.Throws<AgentStartupException>(() => Create().PrepareDataDirectories());

        Assert.Equal(AgentExitCodes.InvalidConfiguration, ex.ExitCode);
        Assert.Contains(_logger.Collector.GetSnapshot(), r => r.Id.Id == 1003);
        Assert.Empty(_fs.Calls);
    }

    [Theory]
    [Trait("Req", "FE-11")]
    [Trait("Req", "SC-01")]
    [InlineData("cache", UnsafeDirectoryReason.UntrustedOwner)]
    [InlineData("cache", UnsafeDirectoryReason.ReparsePoint)]
    [InlineData("media", UnsafeDirectoryReason.ReparsePoint)]
    [InlineData("media", UnsafeDirectoryReason.UntrustedOwner)]
    public void UnsafeCacheOrMedia_FalseWithoutChanges(string which, string reason)
    {
        Directory.CreateDirectory(Media);
        var target = which == "cache" ? Cache : Media;
        if (reason == UnsafeDirectoryReason.ReparsePoint)
        {
            _fs.ReparsePoints.Add(target);
        }
        else
        {
            _fs.Owners[target] = Client;
        }

        _fs.Mismatched.Add(target);

        Assert.False(Create().PrepareCacheDirectories(Client));

        Assert.DoesNotContain(_fs.Calls, c => c.EndsWith(target, StringComparison.OrdinalIgnoreCase));
        var record = Assert.Single(_logger.Collector.GetSnapshot(), r => r.Id.Id == 1014);
        Assert.Contains(reason, record.Message, StringComparison.Ordinal);
    }

    // Req: SC-01, SC-07, D-31, Q89 - piano 054, par. 5.3, criterio 9: proprietario esplicito e verifica dopo la creazione.
    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "D-31")]
    public void EveryCreatedFolder_OwnerSystemExplicit()
    {
        var directories = Create();

        directories.PrepareDataDirectories();
        Assert.True(directories.PrepareCacheDirectories(Client));

        Assert.Equal(4, _fs.CreateOwners.Count);
        Assert.All(_fs.CreateOwners.Values, owner => Assert.Equal("S-1-5-18", owner.Value));
    }

    public static TheoryData<string, string> HijackKinds => new()
    {
        { "root", "client-owner" },
        { "root", "reparse" },
        { "root", "acl" },
        { "root", "file" },
        { "agent", "client-owner" },
        { "agent", "reparse" },
        { "agent", "acl" },
        { "agent", "file" },
        { "root", "vanish-owner" },
        { "root", "vanish-acl" },
        { "agent", "vanish-owner" },
        { "agent", "vanish-acl" },
        { "root", "vanish" },
        { "agent", "vanish" },
    };

    [Theory]
    [MemberData(nameof(HijackKinds))]
    [Trait("Req", "SC-01")]
    [Trait("Req", "D-31")]
    public void RootOrAgent_ChangedDuringCreate_ExitCode3_NoApply(string which, string kind)
    {
        if (which == "agent")
        {
            Directory.CreateDirectory(Root);
        }

        var target = which == "root" ? Root : Agent;
        _fs.BeforeCreate[target] = path => Hijack(path, kind);

        var ex = Assert.Throws<AgentStartupException>(() => Create().PrepareDataDirectories());

        Assert.Equal(AgentExitCodes.InvalidConfiguration, ex.ExitCode);
        var record = Assert.Single(_logger.Collector.GetSnapshot(), r => r.Id.Id == 1013);
        Assert.Contains(UnsafeDirectoryReason.ChangedDuringCreate, record.Message, StringComparison.Ordinal);
        Assert.Contains(target, record.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_fs.Calls, c => c.StartsWith("apply:", StringComparison.Ordinal));
        Assert.Equal("S-1-5-18", _fs.CreateOwners[target].Value);
        if (which == "root")
        {
            Assert.DoesNotContain("create:" + Agent, _fs.Calls);
        }
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "FE-11")]
    [Trait("Req", "D-31")]
    [InlineData("cache", "client-owner")]
    [InlineData("cache", "reparse")]
    [InlineData("cache", "acl")]
    [InlineData("cache", "file")]
    [InlineData("cache", "vanish-owner")]
    [InlineData("media", "vanish-owner")]
    [InlineData("cache", "vanish-acl")]
    [InlineData("media", "vanish-acl")]
    [InlineData("media", "vanish")]
    [InlineData("media", "client-owner")]
    [InlineData("media", "reparse")]
    [InlineData("media", "acl")]
    [InlineData("media", "file")]
    public void CacheOrMedia_ChangedDuringCreate_FalseWithoutChanges(string which, string kind)
    {
        Directory.CreateDirectory(Root);
        if (which == "media")
        {
            Directory.CreateDirectory(Cache);
        }

        var target = which == "cache" ? Cache : Media;
        _fs.BeforeCreate[target] = path => Hijack(path, kind);

        Assert.False(Create().PrepareCacheDirectories(Client));

        var record = Assert.Single(_logger.Collector.GetSnapshot(), r => r.Id.Id == 1014);
        Assert.Contains(UnsafeDirectoryReason.ChangedDuringCreate, record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_fs.Calls, c => c.StartsWith("apply:", StringComparison.Ordinal));
        if (which == "cache")
        {
            Assert.DoesNotContain("create:" + Media, _fs.Calls);
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void RealCreateProtected_ExplicitOwnerAndProtectedDacl()
    {
        // Il SID dell'utente del test e' assegnabile senza privilegi (SYSTEM lo assegna solo l'agente).
        var real = new WindowsFileSystemSecurity();
        var path = _temp.Combine("real-owner");
        var owner = WindowsIdentity.GetCurrent().User!;
        var expected = ProtectedDirectories.TraversableAcl(Client);

        real.CreateProtected(path, expected, owner);
        try
        {
            Assert.Equal(owner, real.GetOwner(path));
            Assert.True(new DirectoryInfo(path).GetAccessControl().AreAccessRulesProtected);
            Assert.True(real.MatchesExpected(path, expected));
        }
        finally
        {
            ResetForCleanup(path);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void RealCreateProtected_ExistingFolder_LeftUntouched_DetectedByVerification()
    {
        // FileSystemAclExtensions.Create su una cartella gia' esistente non applica l'ACL: la verifica dopo la creazione lo vede.
        var real = new WindowsFileSystemSecurity();
        var path = _temp.Combine("already-there");
        Directory.CreateDirectory(path);
        var before = new DirectoryInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        real.CreateProtected(path, ProtectedDirectories.AgentAcl(), WindowsIdentity.GetCurrent().User!);

        Assert.Equal(before, new DirectoryInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        Assert.False(real.MatchesExpected(path, ProtectedDirectories.AgentAcl()));
    }

    /// <summary>Simula cio' che il cliente puo' fare tra il controllo <c>Exists</c> e la creazione.</summary>
    private void Hijack(string path, string kind)
    {
        switch (kind)
        {
            case "file":
                throw new IOException("Un file con lo stesso nome esiste gia'.");
            case "reparse":
                Directory.CreateDirectory(path);
                _fs.ReparsePoints.Add(path);
                break;
            case "vanish-owner":
                // Piano 070 (N-7): cartella sparita tra la creazione e la verifica (Inspect).
                _fs.Throws["owner:" + path] = new DirectoryNotFoundException("sparita");
                break;
            case "vanish-acl":
                // Piano 070 (N-7): cartella sparita durante la lettura dell'ACL (MatchesExpected).
                _fs.Throws["acl:" + path] = new FileNotFoundException("sparita");
                break;
            case "vanish":
                // Piano 070 (N-7): creata e subito rimossa da altri prima della verifica.
                _fs.AfterCreate[path] = p => Directory.Delete(p);
                break;
            case "acl":
                Directory.CreateDirectory(path);
                _fs.Mismatched.Add(path);
                break;
            default:
                Directory.CreateDirectory(path);
                _fs.Owners[path] = Client;
                break;
        }
    }

    [Fact]
    [Trait("Req", "Q70")]
    public void CurrentUser_DataDirectories_NoAclCalls()
    {
        var options = Options.Create(new AgentOptions { SessionMode = AgentSessionMode.CurrentUser, DataDirectory = Agent, CacheDirectory = Cache });
        var directories = new DataDirectories(options, _acl, Create(AgentSessionMode.CurrentUser), NullLogger<DataDirectories>.Instance);

        directories.Prepare();

        Assert.Empty(_fs.Calls);
        Assert.True(Directory.Exists(Agent));
        Assert.True(Directory.Exists(Cache));
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void RealCreateProtected_OnlySystemAdminsAndClient_Protected()
    {
        var real = new WindowsFileSystemSecurity();
        var path = _temp.Combine("real-root");
        var expected = ProtectedDirectories.TraversableAcl(Client);

        real.CreateProtected(path, expected, WindowsIdentity.GetCurrent().User!);
        try
        {
            var security = new DirectoryInfo(path).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = Rules(security);
            Assert.All(rules, r => Assert.False(r.IsInherited));
            Assert.Equal(new[] { Administrators.Value, Client.Value, LocalSystem.Value }.Order(StringComparer.Ordinal), rules.Select(r => r.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal));
            Assert.DoesNotContain(rules, r => BroadGroups.Contains((SecurityIdentifier)r.IdentityReference));
            var client = Assert.Single(rules, r => r.IdentityReference.Equals(Client));
            Assert.Equal(InheritanceFlags.None, client.InheritanceFlags);
            Assert.Equal((FileSystemRights)0, client.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership));

            // MatchesExpected reale: uguale alla stessa ACL, diverso da un'altra.
            Assert.True(real.MatchesExpected(path, expected));
            Assert.False(real.MatchesExpected(path, ProtectedDirectories.AgentAcl()));
        }
        finally
        {
            ResetForCleanup(path);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void RealJunction_DetectedAsReparsePoint_OwnerIsTestUser()
    {
        var real = new WindowsFileSystemSecurity();
        var target = _temp.Combine("target");
        var link = _temp.Combine("link");
        Directory.CreateDirectory(target);
        if (!MakeJunction(link, target))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        Assert.True(real.Exists(link));
        Assert.True(real.IsReparsePoint(link));
        Assert.True(real.IsDirectory(link));
        Assert.False(real.IsReparsePoint(target));

        using var identity = WindowsIdentity.GetCurrent();
        var owner = real.GetOwner(target);
        Assert.True(owner == identity.User || owner == Administrators, $"Proprietario inatteso: {owner}");
        Directory.Delete(link);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void RealJunctionAsMedia_CacheUnavailable_TargetAclUntouched()
    {
        // Cache e media reali in una cartella temporanea: media e' una junction verso una cartella di prova.
        var real = new WindowsFileSystemSecurity();
        var target = _temp.Combine("decoy");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(Cache);
        if (!MakeJunction(Media, target))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        var before = new DirectoryInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var directories = new ProtectedDirectories(
            Options.Create(new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = Agent, CacheDirectory = Cache }),
            new OwnerTrustingFileSystem(real),
            _acl,
            new FakeAccounts(Client),
            _logger);

        Assert.False(directories.PrepareCacheDirectories(Client));

        Assert.Equal(before, new DirectoryInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        Directory.Delete(Media);
    }

    internal static bool MakeJunction(string link, string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(10_000);
            return process.HasExited && process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static List<FileSystemAccessRule> Rules(DirectorySecurity security) =>
        [.. security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()];

    private static void AssertAcl(DirectorySecurity security, bool? clientInherited)
    {
        Assert.True(security.AreAccessRulesProtected);
        var rules = Rules(security);
        Assert.DoesNotContain(rules, r => BroadGroups.Contains((SecurityIdentifier)r.IdentityReference));
        Assert.Equal(FileSystemRights.FullControl, Assert.Single(rules, r => r.IdentityReference.Equals(LocalSystem)).FileSystemRights);
        Assert.Equal(FileSystemRights.FullControl, Assert.Single(rules, r => r.IdentityReference.Equals(Administrators)).FileSystemRights);
        var client = rules.Where(r => r.IdentityReference.Equals(Client)).ToList();
        if (clientInherited is null)
        {
            Assert.Empty(client);
            return;
        }

        var rule = Assert.Single(client);
        Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, rule.FileSystemRights);
        Assert.Equal(clientInherited.Value ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None, rule.InheritanceFlags);
    }

    /// <summary>La cartella ora e' solo di SYSTEM e Administrators: il proprietario (il test) la riapre per cancellarla.</summary>
    private static void ResetForCleanup(string path)
    {
        var reset = new DirectorySecurity();
        reset.AddAccessRule(new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(reset);
    }

    /// <summary>File system reale, ma con il proprietario sempre fidato (le cartelle temporanee sono dell'utente del test).</summary>
    private sealed class OwnerTrustingFileSystem(WindowsFileSystemSecurity real) : IFileSystemSecurity
    {
        public bool Exists(string path) => real.Exists(path);

        public bool IsDirectory(string path) => real.IsDirectory(path);

        public bool IsReparsePoint(string path) => real.IsReparsePoint(path);

        public SecurityIdentifier? GetOwner(string path) => LocalSystem;

        public bool MatchesExpected(string path, DirectorySecurity expected) => real.MatchesExpected(path, expected);

        public void CreateProtected(string path, DirectorySecurity security, SecurityIdentifier owner) => throw new InvalidOperationException("Non atteso.");

        public void ApplyProtected(string path, DirectorySecurity security) => throw new InvalidOperationException("Nessuna ACL se una cartella del gruppo non e' sicura.");
    }
}
