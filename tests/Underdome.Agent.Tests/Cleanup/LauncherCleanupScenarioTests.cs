using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-09, SC-06, SC-07 - piano 071, par. 7.1 criterio 7: per Steam, Epic, Riot, Battle.net e Discord, dopo i passi
// DeleteClientProfile e CleanLauncherData nessun file di accesso resta (nel profilo finto o nella cartella del launcher) e i dati
// della libreria restano intatti. Profilo e cartelle solo in %TEMP%, DeleteProfileW finto che cancella la cartella.
public sealed class LauncherCleanupScenarioTests
{
    private static readonly string[] SteamPatterns = [@"config\loginusers.vdf", @"config\config.vdf", "ssfn*", @"config\avatarcache", "userdata"];

    public static TheoryData<string, string[], string[], string[]> Launchers => new()
    {
        {
            "Steam",
            [@"AppData\Local\Steam\htmlcache\Cookies"],
            [@"Steam\config\loginusers.vdf", @"Steam\config\config.vdf", @"Steam\ssfn5551234", @"Steam\config\avatarcache\1.png", @"Steam\userdata\42\config\localconfig.vdf"],
            [@"Steam\steamapps\libraryfolders.vdf", @"Steam\steamapps\common\Gioco\gioco.exe", @"Steam\steam.exe"]
        },
        {
            "Epic",
            [@"AppData\Local\EpicGamesLauncher\Saved\Config\Windows\GameUserSettings.ini", @"AppData\Local\EpicGamesLauncher\Saved\webcache_4430\Cookies"],
            [],
            [@"Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe"]
        },
        {
            "Riot",
            [@"AppData\Local\Riot Games\Riot Client\Data\RiotGamesPrivateSettings.yaml"],
            [],
            [@"Riot Games\League of Legends\LeagueClient.exe"]
        },
        {
            "BattleNet",
            [@"AppData\Roaming\Battle.net\Battle.net.config", @"AppData\Local\Battle.net\BrowserCaches\Cookies"],
            [],
            [@"Call of Duty\_retail_\cod.exe"]
        },
        {
            "Discord",
            [@"AppData\Roaming\discord\Local Storage\leveldb\000003.log"],
            [],
            [@"Games\readme.txt"]
        },
    };

    [Theory]
    [Trait("Req", "SC-09")]
    [MemberData(nameof(Launchers))]
    public async Task DeleteProfileThenLauncherData_NoLoginFilesLeft_LibraryIntact(string launcher, string[] profileFiles, string[] installFiles, string[] libraryFiles)
    {
        using var kit = new CleanupStepKit(o =>
        {
            // Solo Steam ha una voce iniziale fuori dal profilo (par. 5.4); gli altri spariscono con il profilo.
            var steam = new AgentLauncherDataOptions { Launcher = "Steam", Root = string.Empty };
            foreach (var pattern in SteamPatterns)
            {
                steam.Patterns.Add(pattern);
            }

            o.Cleanup.LauncherData.Add(steam);
        });
        var installs = kit.Temp.Combine("Program Files (x86)");
        kit.Options.Value.Cleanup.LauncherData[0].Root = Path.Combine(installs, "Steam");
        var profile = kit.Temp.Combine(@"Users\Cliente");
        var sid = CleanupStepKit.ClientSid.Value;
        foreach (var file in profileFiles)
        {
            Write(Path.Combine(profile, file));
        }

        foreach (var file in installFiles.Concat(libraryFiles))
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

        Assert.All(profileFiles, file => Assert.False(File.Exists(Path.Combine(profile, file)), file));
        Assert.All(installFiles, file => Assert.False(File.Exists(Path.Combine(installs, file)), file));
        Assert.All(libraryFiles, file => Assert.True(File.Exists(Path.Combine(installs, file)), file));
    }

    private static void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }
}
