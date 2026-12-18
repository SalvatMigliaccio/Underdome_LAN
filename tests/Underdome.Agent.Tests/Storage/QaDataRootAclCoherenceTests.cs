using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Hosting;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Storage;

// Req: SC-01, SC-07, D-31 - piani 052 e 053 (verifica QA indipendente). Coerenza fra l'ACL della radice scritta da
// Install-UnderdomeStation.ps1 (New-StationDataRootSecurity) e quella attesa dall'agente (TraversableAcl): stesse voci
// SDDL del test Pester gemello, e una cartella creata con quelle voci e' "gia' attesa" per l'agente (nessuna riapplicazione).
// Junction con destinazione sparita: l'agente la riconosce senza seguirla. Solo cartelle temporanee, mai %ProgramData%.
public sealed partial class QaDataRootAclCoherenceTests : IDisposable
{
    // Stesso SID e stesse voci del test Pester 'coincide con l equivalente icacls dell agente (TraversableAcl)'
    // in scripts/station/tests/Install-UnderdomeStation.Tests.ps1.
    private const string ClientSidValue = "S-1-5-21-1000-2000-3000-1001";
    private static readonly SecurityIdentifier Client = new(ClientSidValue);
    private static readonly string[] ScriptAces =
        ["(A;OICI;FA;;;SY)", "(A;OICI;FA;;;BA)", $"(A;;0x1200a9;;;{ClientSidValue})"];

    private readonly TempDirectory _temp = new("qa-dataroot");

    public void Dispose() => _temp.Dispose();

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-07")]
    public void TraversableAcl_SameAcesAsInstallScript_Protected()
    {
        var sddl = ProtectedDirectories.TraversableAcl(Client).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        Assert.StartsWith("D:P", sddl, StringComparison.Ordinal);
        Assert.Equal(ScriptAces.Order(StringComparer.Ordinal), Aces(sddl).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-07")]
    public void FolderCreatedWithScriptAcl_MatchesAgentExpectation_NoReapply()
    {
        var real = new WindowsFileSystemSecurity();
        var path = _temp.Combine("root-from-script");
        var fromScript = new DirectorySecurity();
        fromScript.SetSecurityDescriptorSddlForm("D:P" + string.Concat(ScriptAces), AccessControlSections.Access);

        real.CreateProtected(path, fromScript, WindowsIdentity.GetCurrent().User!);
        try
        {
            Assert.True(real.MatchesExpected(path, ProtectedDirectories.TraversableAcl(Client)));
            Assert.False(real.MatchesExpected(path, ProtectedDirectories.TraversableAcl(clientSid: null)));
        }
        finally
        {
            ResetForCleanup(path);
        }
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "D-31")]
    public void DanglingJunctionAsRoot_DetectedWithoutFollowing_ExitCode3_TargetNotRecreated()
    {
        var real = new WindowsFileSystemSecurity();
        var target = _temp.Combine("gone");
        var root = _temp.Combine("Underdome");
        Directory.CreateDirectory(target);
        if (!ProtectedDirectoriesTests.MakeJunction(root, target))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        Directory.Delete(target);
        try
        {
            Assert.True(real.Exists(root), "Una junction con destinazione assente deve risultare esistente.");
            Assert.True(real.IsReparsePoint(root));

            var logger = new FakeLogger<ProtectedDirectories>();
            var directories = new ProtectedDirectories(
                Options.Create(new AgentOptions
                {
                    SessionMode = AgentSessionMode.Wts,
                    DataDirectory = Path.Combine(root, "Agent"),
                    CacheDirectory = Path.Combine(root, "Cache"),
                }),
                new NoWriteFileSystem(real),
                new FakeAclInspector(),
                new FakeAccounts(Client),
                logger);

            var ex = Assert.Throws<AgentStartupException>(directories.PrepareDataDirectories);
            Assert.Equal(AgentExitCodes.InvalidConfiguration, ex.ExitCode);
            Assert.Contains(logger.Collector.GetSnapshot(), r => r.Id.Id == 1013 && r.Message.Contains(UnsafeDirectoryReason.ReparsePoint, StringComparison.Ordinal));
            Assert.False(Directory.Exists(target), "La destinazione della junction non deve essere ricreata.");
        }
        finally
        {
            Directory.Delete(root);
        }
    }

    private static List<string> Aces(string sddl) => [.. AceRegex().Matches(sddl).Select(m => m.Value)];

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex AceRegex();

    private static void ResetForCleanup(string path)
    {
        var reset = new DirectorySecurity();
        reset.AddAccessRule(new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(reset);
    }

    /// <summary>File system reale in lettura, proprietario sempre fidato; ogni scrittura e' un errore del test.</summary>
    private sealed class NoWriteFileSystem(WindowsFileSystemSecurity real) : IFileSystemSecurity
    {
        private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

        public bool Exists(string path) => real.Exists(path);

        public bool IsDirectory(string path) => real.IsDirectory(path);

        public bool IsReparsePoint(string path) => real.IsReparsePoint(path);

        public SecurityIdentifier? GetOwner(string path) => LocalSystem;

        public bool MatchesExpected(string path, DirectorySecurity expected) => real.MatchesExpected(path, expected);

        public void CreateProtected(string path, DirectorySecurity security, SecurityIdentifier owner) => throw new InvalidOperationException("Nessuna creazione attraverso un collegamento.");

        public void ApplyProtected(string path, DirectorySecurity security) => throw new InvalidOperationException("Nessuna ACL attraverso un collegamento.");
    }
}
