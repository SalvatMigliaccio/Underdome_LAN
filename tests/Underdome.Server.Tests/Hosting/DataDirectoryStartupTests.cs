using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Hosting;

// Req: SC-13, NF-09 - cartella dei dati creata dall'host vero (piano 007, criterio 9), aggiunti da qa-engineer.
// Coprono lo scostamento della par. 10 (EnsureCreated in DataDirectoryInitializer.StartingAsync):
// con una configurazione non valida la cartella non si crea; con RestrictAcl = true l'host la crea con l'ACL di 5.4.
// Solo cartelle temporanee della fabbrica: mai la cartella dati di sistema.
[SupportedOSPlatform("windows")]
public sealed class DataDirectoryStartupTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    [Trait("Req", "SC-13")]
    public async Task CreateClient_HttpEndpoint_DataDirectoryNotCreated(string environment)
    {
        await using var factory = new UnderdomeServerFactory(environment)
            .WithSettings(new Dictionary<string, string?> { ["Kestrel:Endpoints:Https:Url"] = "http://localhost:5443" });

        Assert.Throws<HostStartupFailedException>(() => factory.CreateClient());

        Assert.False(Directory.Exists(factory.DataDirectory), "con configurazione non valida la cartella dei dati non va creata");
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task HostStart_RestrictAclTrue_CreatesProtectedAclWithOnlyAllowedIdentities()
    {
        await using var factory = new UnderdomeServerFactory("Production")
            .WithSettings(new Dictionary<string, string?> { ["Storage:RestrictAcl"] = "true" });

        using var client = factory.CreateClient();

        Assert.True(Directory.Exists(factory.DataDirectory));
        var security = new DirectoryInfo(factory.DataDirectory).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "l'ACL non deve ereditare dalla cartella padre");
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        Assert.All(rules, r => Assert.False(r.IsInherited));

        using var current = WindowsIdentity.GetCurrent();
        var expected = new HashSet<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
            current.User!,
        };
        var actual = rules.Select(r => (SecurityIdentifier)r.IdentityReference).ToHashSet();
        Assert.True(expected.SetEquals(actual), "identita' trovate: " + string.Join(", ", actual));
    }
}
