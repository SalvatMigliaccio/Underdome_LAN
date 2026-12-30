using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-09, SC-06, SC-07 - piano 071, par. 7.1 criterio 7: per Steam, Epic, Riot, Battle.net e Discord, dopo i passi
// DeleteClientProfile e CleanLauncherData nessun file di accesso resta (nel profilo finto o nella cartella del launcher) e i dati
// della libreria restano intatti. Profilo e cartelle solo in %TEMP%, DeleteProfileW finto che cancella la cartella.
// Piano 078, criterio 6 (M-2): anche EA app (solo profilo, Q131 = A) e Ubisoft Connect (cartella d'installazione: cache di accesso
// cancellata, savegames e giochi intatti); per Steam anche SteamAppData.vdf, coplay_*.vdf e logs. Le voci LauncherData sono quelle
// di appsettings.json, con Root spostata nella cartella temporanea; i file degli scenari stanno in TestData\launcher-scenarios.json.
public sealed class LauncherCleanupScenarioTests
{
    private const string ProgramFilesX86 = @"C:\Program Files (x86)";

    private sealed record Scenario(string Launcher, string[] ProfileFiles, string[] InstallFiles, string[] LibraryFiles);

    private sealed record ScenarioFile(Scenario[] Scenarios);

    private static Scenario[] LoadScenarios()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Cleanup", "TestData", "launcher-scenarios.json"));
        return JsonSerializer.Deserialize<ScenarioFile>(json)!.Scenarios;
    }

    public static TheoryData<string> Launchers
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var scenario in LoadScenarios())
            {
                data.Add(scenario.Launcher);
            }

            return data;
        }
    }

    /// <summary>Voci <c>Agent:Cleanup:LauncherData</c> del file versionato.</summary>
    private static IReadOnlyList<AgentLauncherDataOptions> VersionedLauncherData()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build();
        var options = new AgentOptions();
        configuration.GetSection("Agent").Bind(options);
        return [.. options.Cleanup.LauncherData];
    }

    [Fact]
    [Trait("Req", "SC-09")]
    public void Scenarios_CoverEveryLauncherOfTheRoom()
    {
        Assert.Equal(
            ["BattleNet", "Discord", "EA app", "Epic", "Riot", "Steam", "Ubisoft Connect"],
            LoadScenarios().Select(s => s.Launcher).Order(StringComparer.Ordinal));
    }

    [Theory]
    [Trait("Req", "SC-09")]
    [MemberData(nameof(Launchers))]
    public async Task DeleteProfileThenLauncherData_NoLoginFilesLeft_LibraryIntact(string launcher)
    {
        var scenario = LoadScenarios().Single(s => s.Launcher == launcher);
        using var kit = new CleanupStepKit();
        var installs = kit.Temp.Combine("Program Files (x86)");

        // Solo Steam e Ubisoft Connect hanno voci fuori dal profilo (piano 071 par. 5.4, piano 078 par. 5.4); gli altri, EA app
        // compresa, spariscono con il profilo. Root reale sotto "C:\Program Files (x86)" spostata in quella temporanea.
        foreach (var versioned in VersionedLauncherData())
        {
            Assert.StartsWith(ProgramFilesX86 + @"\", versioned.Root, StringComparison.OrdinalIgnoreCase);
            var entry = new AgentLauncherDataOptions { Launcher = versioned.Launcher, Root = installs + versioned.Root[ProgramFilesX86.Length..] };
            foreach (var pattern in versioned.Patterns)
            {
                entry.Patterns.Add(pattern);
            }

            kit.Options.Value.Cleanup.LauncherData.Add(entry);
        }

        var profile = kit.Temp.Combine(@"Users\Cliente");
        var sid = CleanupStepKit.ClientSid.Value;
        foreach (var file in scenario.ProfileFiles)
        {
            Write(Path.Combine(profile, file));
        }

        foreach (var file in scenario.InstallFiles.Concat(scenario.LibraryFiles))
        {
            Write(Path.Combine(installs, file));
        }

        kit.Locator.Profile = () => Directory.Exists(profile) ? CleanupStepKit.Profile(profile, AgentUnit.T0.AddDays(-1)) : null;
        kit.ProfileList.Keys.Add(sid);
        kit.ProfileApi.OnSuccess = (_, path) =>
        {
            kit.ProfileList.Keys.Remove(sid);
            Directory.Delete(path, recursive: true);
        };

        Assert.True((await kit.Delete().RunAsync(TestContext.Current.CancellationToken)).Succeeded, launcher);
        Assert.True((await kit.Launchers().RunAsync(TestContext.Current.CancellationToken)).Succeeded, launcher);

        Assert.All(scenario.ProfileFiles, file => Assert.False(File.Exists(Path.Combine(profile, file)), file));
        Assert.All(scenario.InstallFiles, file => Assert.False(File.Exists(Path.Combine(installs, file)), file));
        Assert.All(scenario.LibraryFiles, file => Assert.True(File.Exists(Path.Combine(installs, file)), file));
    }

    private static void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
