using System.Text.Json;
using System.Text.RegularExpressions;

namespace Underdome.Agent.Tests.Configuration;

// Req: SC-01, SC-07, NF-09 - verifica qa dei piani 077 e 079: i gruppi dell'utente cliente in Agent:ClientGroups devono
// coincidere con quelli creati dal lockdown (ClientGroupName del 072, MaintainerGroupName del 079). Se divergono la pulizia
// fallisce in modo sicuro (client-account-rejected) ma ogni postazione resterebbe Bloccata: meglio accorgersene in CI.
public sealed class QaClientGroupNamesConsistencyTests
{
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Underdome.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Underdome.sln");
    }

    private static string Psd1Value(string psd1, string key)
    {
        var match = Regex.Match(psd1, @"^\s*" + Regex.Escape(key) + @"\s*=\s*'([^']+)'", RegexOptions.Multiline);
        Assert.True(match.Success, $"{key} non trovato in UnderdomeLockdown.psd1");
        return match.Groups[1].Value;
    }

    private static JsonElement AgentSection()
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot(), "src", "Underdome.Agent", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.GetProperty("Agent").Clone();
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "NF-09")]
    public void ClientGroups_MatchLockdownGroupNames()
    {
        var psd1 = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "lockdown", "UnderdomeLockdown.psd1"));
        var clientGroup = Psd1Value(psd1, "ClientGroupName");
        var maintainerGroup = Psd1Value(psd1, "MaintainerGroupName");

        var groups = AgentSection().GetProperty("ClientGroups");
        var required = groups.GetProperty("Required").GetString();
        var forbidden = groups.GetProperty("Forbidden").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Equal(clientGroup, required);
        Assert.Contains(maintainerGroup, forbidden, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(clientGroup, forbidden, StringComparer.OrdinalIgnoreCase);
    }

    // Piano 079 par. 8 (M-5, rischio residuo annotato): l'ambiente filtrato dei processi del cliente non deve far passare le
    // variabili che trasformano un eseguibile Electron firmato (Discord) in un interprete Node.
    [Theory]
    [Trait("Req", "SC-03")]
    [Trait("Req", "SC-05")]
    [InlineData("ELECTRON_RUN_AS_NODE")]
    [InlineData("NODE_OPTIONS")]
    [InlineData("ELECTRON_ENABLE_LOGGING")]
    public void ChildEnvironment_UserVariables_DoNotPassElectronNodeSwitches(string name)
    {
        var variables = AgentSection().GetProperty("ChildEnvironment").GetProperty("UserVariables")
            .EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.DoesNotContain(name, variables, StringComparer.OrdinalIgnoreCase);
    }
}
