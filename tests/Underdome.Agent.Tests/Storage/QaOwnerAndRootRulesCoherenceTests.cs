using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Architecture;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Storage;

// Req: SC-01, SC-07, NF-09, D-31 - piani 054 (par. 5.3-5.4) e 055 (par. 5.1-5.3), verifica QA indipendente della coerenza
// fra lo script d'installazione e l'agente: proprietari ammessi e regole sulla posizione della radice e di CacheDirectory.
// La tabella RootCases e' identica a quella del Describe gemello in scripts/station/tests/QaDataRootCoherence.Tests.ps1
// ('QA 054/055: stesse regole sulla radice'): ogni riga deve dare lo stesso esito nei due lati. Solo testo dei percorsi e
// cartelle temporanee: il vero %ProgramData% non si tocca.
public sealed partial class QaOwnerAndRootRulesCoherenceTests : IDisposable
{
    /// <summary>ProgramData finta, usata solo come testo (nessuna lettura del disco nel validatore).</summary>
    private const string ProgramData = @"C:\QaPD";

    private readonly TempDirectory _temp = new("qa-owner-rules");

    public void Dispose() => _temp.Dispose();

    /// <summary>DataDirectory, CacheDirectory, cartella ProgramData, esito atteso (vero = valida) - uguale alla tabella Pester.</summary>
    public static TheoryData<string, string, string, bool> RootCases => new()
    {
        { @"C:\QaPD\Underdome\Agent", @"C:\QaPD\Underdome\Cache", ProgramData, true },
        { @"C:\QaPD\AltroNome\Agent", @"C:\QaPD\AltroNome\Cache", ProgramData, true },
        { @"c:\qapd\underdome\Agent", @"C:\QAPD\UNDERDOME\Cache", @"C:\QaPD\", true },
        { @"D:\Dati\Underdome\Agent", @"D:\Dati\Underdome\Cache", ProgramData, false },
        { @"C:\QaPD\X\Underdome\Agent", @"C:\QaPD\X\Underdome\Cache", ProgramData, false },
        { @"C:\QaPD\Agent", @"C:\QaPD\Cache", ProgramData, false },
        { @"C:\QaPD\Underdome\Agent", @"C:\QaPD\Underdome\Agent", ProgramData, false },
        { @"C:\QaPD\Underdome\Agent", @"C:\QaPD\Underdome\Agent\Cache", ProgramData, false },
        { @"C:\QaPD\Underdome\Cache\Agent", @"C:\QaPD\Underdome\Cache", ProgramData, false },
        { @"C:\QaPD\Underdome\Agent", @"C:\QaPD\Altro\Cache", ProgramData, false },
        { @"C:\QaPD\Underdome\Agent", @"C:\QaPD\Underdome\Cache", string.Empty, false },
    };

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-01")]
    [MemberData(nameof(RootCases))]
    public void RootRules_SameVerdictAsInstallScript(string data, string cache, string programData, bool valid)
    {
        var failures = new List<string>();

        AgentOptionsValidator.CheckDataRoot(
            new AgentOptions { SessionMode = AgentSessionMode.Wts, DataDirectory = data, CacheDirectory = cache },
            programData,
            failures);

        Assert.True(valid == (failures.Count == 0), $"Atteso {(valid ? "valido" : "non valido")}: {string.Join(" | ", failures)}");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-07")]
    public void InstallScriptOwners_SameTrustedSetAsAgent_CreationOwnerTrusted()
    {
        var (trusted, creation) = ReadStationOwners();

        Assert.Equal(["S-1-5-18", "S-1-5-32-544"], trusted.Order(StringComparer.Ordinal));
        Assert.Equal("S-1-5-32-544", creation);
        Assert.Contains(creation, trusted);
    }

    public static TheoryData<string> ScriptOwners => new() { "S-1-5-18", "S-1-5-32-544" };

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "D-31")]
    [MemberData(nameof(ScriptOwners))]
    public void RootOwnedByInstallScriptOwner_AcceptedByAgent_SubfoldersCreatedWithSystemOwner(string ownerSid)
    {
        // Radice gia' creata dallo script (055: proprietario CreationOwnerSid), sottocartelle create dall'agente (054: SYSTEM).
        var root = _temp.Combine("Underdome");
        Directory.CreateDirectory(root);
        var fs = new FakeFileSystemSecurity();
        fs.Owners[FakeFileSystemSecurity.Key(root)] = new SecurityIdentifier(ownerSid);
        var client = new SecurityIdentifier("S-1-5-21-1000-2000-3000-1001");
        var logger = new FakeLogger<ProtectedDirectories>();
        var directories = new ProtectedDirectories(
            Options.Create(new AgentOptions
            {
                SessionMode = AgentSessionMode.Wts,
                DataDirectory = Path.Combine(root, "Agent"),
                CacheDirectory = Path.Combine(root, "Cache"),
                ClientUserName = "Cliente",
            }),
            fs,
            new FakeAclInspector(),
            new FakeAccounts(client),
            logger);

        directories.PrepareDataDirectories();
        Assert.True(directories.PrepareCacheDirectories(client));

        Assert.DoesNotContain("create:" + FakeFileSystemSecurity.Key(root), fs.Calls);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        Assert.Equal(3, fs.CreateOwners.Count);
        Assert.All(fs.CreateOwners.Values, owner => Assert.Equal(system, owner));
    }

    private static (List<string> Trusted, string Creation) ReadStationOwners()
    {
        var text = File.ReadAllText(Path.Combine(RepoFiles.Root, "scripts", "station", "UnderdomeStation.psd1"));
        var trustedMatch = TrustedOwnersRegex().Match(text);
        var creationMatch = CreationOwnerRegex().Match(text);
        Assert.True(trustedMatch.Success, "TrustedOwnerSids non trovato in UnderdomeStation.psd1.");
        Assert.True(creationMatch.Success, "CreationOwnerSid non trovato in UnderdomeStation.psd1.");
        var trusted = SidRegex().Matches(trustedMatch.Groups[1].Value).Select(m => m.Value).ToList();
        return (trusted, creationMatch.Groups[1].Value);
    }

    [GeneratedRegex(@"^\s*TrustedOwnerSids\s*=\s*@\(([^)]*)\)", RegexOptions.Multiline)]
    private static partial Regex TrustedOwnersRegex();

    [GeneratedRegex(@"^\s*CreationOwnerSid\s*=\s*'([^']+)'", RegexOptions.Multiline)]
    private static partial Regex CreationOwnerRegex();

    [GeneratedRegex(@"S-1-[0-9-]+")]
    private static partial Regex SidRegex();
}
