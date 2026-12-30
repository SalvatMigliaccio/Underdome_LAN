using Underdome.Agent.Cleanup;
using Underdome.Agent.Configuration;
using Underdome.Agent.Tests.Storage;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-06, SC-07, NF-09 - piano 071, criterio 5: solo gli schemi configurati sotto Root, launcher non installato saltato,
// collegamenti mai seguiti, configurazioni pericolose rifiutate dal validatore (codice 3). Solo cartelle in %TEMP%.
public sealed class LauncherDataCleanerTests
{
    private static readonly string[] SteamPatterns = [@"config\loginusers.vdf", @"config\config.vdf", "ssfn*", @"config\avatarcache", "userdata"];

    private static AgentLauncherDataOptions Steam(string root)
    {
        var entry = new AgentLauncherDataOptions { Launcher = "Steam", Root = root };
        foreach (var pattern in SteamPatterns)
        {
            entry.Patterns.Add(pattern);
        }

        return entry;
    }

    private static void Write(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Clean_SteamRoot_TargetsGoneLibraryAndOutsideIntact()
    {
        using var kit = new CleanupStepKit();
        var root = kit.Temp.Combine("Steam");
        Write(Path.Combine(root, @"config\loginusers.vdf"));
        Write(Path.Combine(root, @"config\config.vdf"));
        Write(Path.Combine(root, @"config\avatarcache\a.png"));
        Write(Path.Combine(root, @"config\libraryfolders.vdf"));
        Write(Path.Combine(root, "ssfn123"));
        Write(Path.Combine(root, @"steamapps\libraryfolders.vdf"));
        Write(Path.Combine(root, @"steamapps\common\Gioco\gioco.exe"));
        var outside = kit.Temp.Combine("Esterna");
        Write(Path.Combine(outside, "dati.txt"));
        var junction = ProtectedDirectoriesTests.MakeJunction(Path.Combine(root, "userdata"), outside);
        if (!junction)
        {
            Write(Path.Combine(root, @"userdata\123\config\localconfig.vdf"));
        }

        var cleaner = new LauncherDataCleaner(kit.Time, kit.Folders, new Microsoft.Extensions.Logging.Testing.FakeLogger<LauncherDataCleaner>(kit.Logs));
        Assert.True(await cleaner.CleanAsync(Steam(root), TestContext.Current.CancellationToken));

        Assert.False(File.Exists(Path.Combine(root, @"config\loginusers.vdf")));
        Assert.False(File.Exists(Path.Combine(root, @"config\config.vdf")));
        Assert.False(Directory.Exists(Path.Combine(root, @"config\avatarcache")));
        Assert.False(File.Exists(Path.Combine(root, "ssfn123")));
        Assert.False(Directory.Exists(Path.Combine(root, "userdata")));
        Assert.True(File.Exists(Path.Combine(root, @"config\libraryfolders.vdf")));
        Assert.True(File.Exists(Path.Combine(root, @"steamapps\libraryfolders.vdf")));
        Assert.True(File.Exists(Path.Combine(root, @"steamapps\common\Gioco\gioco.exe")));
        Assert.True(File.Exists(Path.Combine(outside, "dati.txt")));

        // Nel log nome del launcher e schema, mai i nomi dei file trovati.
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Message.Contains("ssfn123", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Clean_JunctionInIntermediateSegment_NotFollowedFails()
    {
        using var kit = new CleanupStepKit();
        var root = kit.Temp.Combine("Steam");
        Directory.CreateDirectory(root);
        var outside = kit.Temp.Combine("Esterna");
        Write(Path.Combine(outside, "loginusers.vdf"));
        if (!ProtectedDirectoriesTests.MakeJunction(Path.Combine(root, "config"), outside))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        try
        {
            var cleaner = new LauncherDataCleaner(kit.Time, kit.Folders, new Microsoft.Extensions.Logging.Testing.FakeLogger<LauncherDataCleaner>(kit.Logs));
            Assert.False(await cleaner.CleanAsync(Steam(root), TestContext.Current.CancellationToken));
            Assert.True(File.Exists(Path.Combine(outside, "loginusers.vdf")));
            Assert.Contains(kit.Logs.GetSnapshot(), r => r.Id.Id == 1627);
        }
        finally
        {
            // Solo il collegamento, prima della cancellazione della cartella temporanea.
            Directory.Delete(Path.Combine(root, "config"));
        }
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Clean_RootMissing_SkippedWithInformation()
    {
        using var kit = new CleanupStepKit();
        var cleaner = new LauncherDataCleaner(kit.Time, kit.Folders, new Microsoft.Extensions.Logging.Testing.FakeLogger<LauncherDataCleaner>(kit.Logs));

        Assert.True(await cleaner.CleanAsync(Steam(kit.Temp.Combine("NonInstallato")), TestContext.Current.CancellationToken));
        Assert.Contains(kit.Logs.GetSnapshot(), r => r.Id.Id == 1626);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Clean_LockedFile_RetriedOnceThenLauncherCleanFailed()
    {
        using var kit = new CleanupStepKit(o => o.Cleanup.LauncherData.Add(Steam(string.Empty)));
        var root = kit.Temp.Combine("Steam");
        var locked = Path.Combine(root, @"config\loginusers.vdf");
        Write(locked);
        kit.Options.Value.Cleanup.LauncherData[0].Root = root;

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await kit.DriveAsync(kit.Launchers().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromMilliseconds(500));

            Assert.Equal(CleanupStepResult.Failure("launcher-clean-failed"), result);
        }

        Assert.Contains(kit.Logs.GetSnapshot(), r => r.Id.Id == 1629 && r.Message.Contains(@"config\loginusers.vdf", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData(@"..\Windows", null)]
    [InlineData("*", null)]
    [InlineData("ssfn*", @"C:\")]
    [InlineData(@"con*fig\x", null)]
    [InlineData(@"C:\x", null)]
    [InlineData("", null)]
    [InlineData("*.*", null)]
    [InlineData(@"config\..\..\x", null)]
    public void Validator_DangerousLauncherData_Fails(string pattern, string? rootOverride)
    {
        using var kit = new CleanupStepKit();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = AgentSessionMode.Wts;
            o.ClientUserName = "Cliente";
            o.DataDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Agent");
            o.CacheDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Cache");
            var entry = new AgentLauncherDataOptions { Launcher = "Steam", Root = rootOverride ?? kit.Temp.Combine("Steam") };
            entry.Patterns.Add(pattern);
            o.Cleanup.LauncherData.Add(entry);
        }).Value;

        var failures = AgentOptionsValidator.Collect(options, "Production", kit.Folders);

        Assert.Contains(failures, f => f.Contains("Agent:Cleanup:LauncherData:0", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("ProgramData")]
    [InlineData("Program Files")]
    [InlineData("Program Files (x86)")]
    [InlineData("Users")]
    [InlineData(@"Windows\System32")]
    [InlineData(@"ProgramData\Underdome")]
    [InlineData(@"ProgramData\Underdome\Agent\x")]
    public void Validator_RootIsSystemFolder_Fails(string relative)
    {
        using var kit = new CleanupStepKit();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = AgentSessionMode.Wts;
            o.ClientUserName = "Cliente";
            o.DataDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Agent");
            o.CacheDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Cache");
            var entry = new AgentLauncherDataOptions { Launcher = "Steam", Root = kit.Temp.Combine(relative) };
            entry.Patterns.Add("ssfn*");
            o.Cleanup.LauncherData.Add(entry);
        }).Value;

        var failures = AgentOptionsValidator.Collect(options, "Production", kit.Folders);

        Assert.Contains(failures, f => f.Contains("Agent:Cleanup:LauncherData:0:Root", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_SteamEntryUnderProgramFilesX86_Valid()
    {
        using var kit = new CleanupStepKit();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = AgentSessionMode.Wts;
            o.ClientUserName = "Cliente";
            o.DataDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Agent");
            o.CacheDirectory = Path.Combine(kit.Folders.ProgramData, @"Underdome\Cache");
            o.Cleanup.LauncherData.Add(Steam(Path.Combine(kit.Folders.ProgramFilesX86, "Steam")));
        }).Value;

        var failures = AgentOptionsValidator.Collect(options, "Production", kit.Folders);

        Assert.DoesNotContain(failures, f => f.Contains("LauncherData", StringComparison.Ordinal));
    }

    // ---- Piano 078, par. 5.3, criterio 5 (M-1): antenati di Root e radici protette. ----

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clean_AncestorOrRootIsJunction_LauncherCleanFailedExternalIntact(bool rootItself)
    {
        using var kit = new CleanupStepKit(o => o.Cleanup.LauncherData.Add(Steam(string.Empty)));
        var outside = kit.Temp.Combine("Esterna");
        var target = rootItself ? Path.Combine(outside, "Steam") : outside;
        Write(Path.Combine(outside, @"Steam\config\loginusers.vdf"));
        Write(Path.Combine(outside, @"Steam\ssfn999"));
        var link = kit.Temp.Combine(rootItself ? @"Programmi\Steam" : "Programmi");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!ProtectedDirectoriesTests.MakeJunction(link, target))
        {
            Assert.Skip("mklink /J non disponibile su questa macchina.");
        }

        try
        {
            kit.Options.Value.Cleanup.LauncherData[0].Root = kit.Temp.Combine(@"Programmi\Steam");

            var result = await kit.DriveAsync(kit.Launchers().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromMilliseconds(500));

            Assert.Equal(CleanupStepResult.Failure("launcher-clean-failed"), result);
            Assert.True(File.Exists(Path.Combine(outside, @"Steam\config\loginusers.vdf")));
            Assert.True(File.Exists(Path.Combine(outside, @"Steam\ssfn999")));
            var warning = Assert.Single(kit.Logs.GetSnapshot(), r => r.Id.Id == 1636);
            Assert.Contains("Steam", warning.Message, StringComparison.Ordinal);

            // Nel log launcher e profondita', mai percorsi.
            Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Message.Contains(kit.Temp.Path, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            // Solo il collegamento, prima della cancellazione della cartella temporanea.
            Directory.Delete(link);
        }
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public async Task Clean_MissingAncestor_SkippedAsNotInstalled()
    {
        using var kit = new CleanupStepKit();
        var cleaner = new LauncherDataCleaner(kit.Time, kit.Folders, new Microsoft.Extensions.Logging.Testing.FakeLogger<LauncherDataCleaner>(kit.Logs));

        Assert.True(await cleaner.CleanAsync(Steam(kit.Temp.Combine(@"Assente\Ubisoft\Ubisoft Game Launcher")), TestContext.Current.CancellationToken));
        Assert.Contains(kit.Logs.GetSnapshot(), r => r.Id.Id == 1626);
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Id.Id == 1636);
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData(@"ProgramData\EA Desktop")]
    [InlineData(@"Users\Public\Steam")]
    public async Task Clean_RootInsideProgramDataOrProfiles_DefenseInDepthNothingDeleted(string relative)
    {
        // Il validatore la rifiuta gia' (codice 3); il cleaner non la pulisce comunque.
        using var kit = new CleanupStepKit();
        var root = kit.Temp.Combine(relative);
        Write(Path.Combine(root, @"config\loginusers.vdf"));
        var cleaner = new LauncherDataCleaner(kit.Time, kit.Folders, new Microsoft.Extensions.Logging.Testing.FakeLogger<LauncherDataCleaner>(kit.Logs));

        Assert.False(await cleaner.CleanAsync(Steam(root), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(root, @"config\loginusers.vdf")));
        Assert.Contains(kit.Logs.GetSnapshot(), r => r.Id.Id == 1625 && r.Message.Contains("root-protected", StringComparison.Ordinal));
    }

    // ---- Piano 078, rilavoro m4: nessuna cancellazione con una sessione del cliente ancora presente. ----

    private static string SteamKitWithFiles(CleanupStepKit kit)
    {
        var root = kit.Temp.Combine("Steam");
        Write(Path.Combine(root, @"config\loginusers.vdf"));
        Write(Path.Combine(root, "ssfn123"));
        kit.Options.Value.Cleanup.LauncherData[0].Root = root;
        return root;
    }

    [Theory]
    [Trait("Req", "SC-06")]
    [Trait("Req", "SC-07")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Step_ClientSessionPresent_LauncherCleanFailedNothingDeleted(bool disconnected)
    {
        using var kit = new CleanupStepKit(o => o.Cleanup.LauncherData.Add(Steam(string.Empty)));
        var root = SteamKitWithFiles(kit);
        kit.Wts.Add(2, "Cliente", disconnected ? WtsSessionState.Disconnected : WtsSessionState.Active);

        var result = await kit.Launchers().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("launcher-clean-failed"), result);
        Assert.True(File.Exists(Path.Combine(root, @"config\loginusers.vdf")));
        Assert.True(File.Exists(Path.Combine(root, "ssfn123")));
        Assert.Empty(kit.Wts.Logoffs);
        var warning = Assert.Single(kit.Logs.GetSnapshot(), r => r.Id.Id == 1637);
        Assert.Contains("1 sessioni", warning.Message, StringComparison.Ordinal);

        // Nessun dato sensibile nel log: niente nome utente, niente percorsi.
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Message.Contains("Cliente", StringComparison.Ordinal));
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Message.Contains(kit.Temp.Path, StringComparison.OrdinalIgnoreCase));

        // Nessuna voce del cleaner: la pulizia non e' nemmeno cominciata.
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Category is not null && r.Category.EndsWith(nameof(LauncherDataCleaner), StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Step_NoClientSession_CleansAsBefore()
    {
        using var kit = new CleanupStepKit(o => o.Cleanup.LauncherData.Add(Steam(string.Empty)));
        var root = SteamKitWithFiles(kit);

        // Sessione di un altro utente (amministratore) e sessione 0: non contano.
        kit.Wts.Add(0, "Cliente", WtsSessionState.Disconnected);
        kit.Wts.Add(3, "Admin", WtsSessionState.Active);

        var result = await kit.DriveAsync(kit.Launchers().RunAsync(TestContext.Current.CancellationToken), TimeSpan.FromMilliseconds(500));

        Assert.True(result.Succeeded);
        Assert.False(File.Exists(Path.Combine(root, @"config\loginusers.vdf")));
        Assert.False(File.Exists(Path.Combine(root, "ssfn123")));
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Id.Id == 1637);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Step_CurrentUserMode_SkippedEvenWithClientSession()
    {
        using var kit = new CleanupStepKit(o => o.Cleanup.LauncherData.Add(Steam(string.Empty)), AgentSessionMode.CurrentUser);
        var root = SteamKitWithFiles(kit);
        kit.Wts.Add(2, "Cliente", WtsSessionState.Active);

        var result = await kit.Launchers().RunAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(File.Exists(Path.Combine(root, @"config\loginusers.vdf")));
        Assert.Equal(0, kit.Wts.Calls);
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Id.Id == 1637);
    }
}
