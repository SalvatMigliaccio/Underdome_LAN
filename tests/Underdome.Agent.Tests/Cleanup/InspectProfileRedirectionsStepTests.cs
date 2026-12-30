using Underdome.Agent.Cleanup;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-06 - piano 071, criterio 4 (Q118 = A): cartelle conosciute o variabili reindirizzate fuori dal profilo → profile-redirected,
// senza cancellare nulla; hive non caricato → riuscito con Information. Nel log mai i valori.
public sealed class InspectProfileRedirectionsStepTests
{
    private const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    private static CleanupStepKit Arrange(params UserHiveValue[] values)
    {
        var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0);
        kit.Hive.Values = [.. values];
        return kit;
    }

    public static TheoryData<string, string, bool> Cases => new()
    {
        { "AppData", @"%USERPROFILE%\AppData\Roaming", true },
        { "Local AppData", @"%LOCALAPPDATA%", true },
        { "AppData", @"D:\Games\x", false },
        { "Personal", @"\\srv\d", false },
        { "Personal", @"%USERPROFILE%\..\Altro", false },
        { "Desktop", @"%NONESISTE%\Desktop", false },
        { "!Do not use this registry key", "Use the SHGetFolderPath or SHGetKnownFolderPath function instead", true },
        { "Path", @"%USERPROFILE%\AppData\Local\Microsoft\WindowsApps;", true },
        { "Path", @"%USERPROFILE%\AppData\Local\Microsoft\WindowsApps;D:\Tools", false },
    };

    [Theory]
    [Trait("Req", "SC-06")]
    [MemberData(nameof(Cases))]
    public async Task Run_Value_RedirectedOnlyOutsideProfile(string name, string value, bool contained)
    {
        using var kit = Arrange(new UserHiveValue(ShellFolders, name, value));

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(contained ? CleanupStepResult.Success : CleanupStepResult.Failure("profile-redirected"), result);
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Message.Contains(value, StringComparison.OrdinalIgnoreCase) && value.Contains('\\', StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_FontsSystemFolder_Allowed()
    {
        using var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0);
        kit.Hive.Values = [new UserHiveValue(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "Fonts", Path.Combine(kit.Folders.Windows, "Fonts"))];

        Assert.True((await kit.Inspect().RunAsync(TestContext.Current.CancellationToken)).Succeeded);
    }

    // qa M6: l'eccezione Fonts (scostamento dichiarato nel piano 071) vale solo per la cartella dei caratteri di Windows, non per
    // qualunque valore chiamato "Fonts".
    [Theory]
    [Trait("Req", "SC-06")]
    [InlineData(@"D:\Games\Fonts")]
    [InlineData(@"\\srv\Fonts")]
    [InlineData("SYSTEM32")]
    [InlineData(@"%SystemRoot%\Fonts\..\Temp")]
    public async Task Run_FontsOutsideWindowsFonts_Redirected(string target)
    {
        using var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0);
        var value = target == "SYSTEM32" ? Path.Combine(kit.Folders.Windows, "System32") : target;
        kit.Hive.Values = [new UserHiveValue(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "Fonts", value)];

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), result);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_FontsViaSystemRootVariable_Allowed()
    {
        // Windows scrive %SystemRoot%\Fonts espanso; anche la forma con variabile della macchina e' la stessa cartella.
        using var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0);
        kit.Hive.Values = [new UserHiveValue(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "Fonts", @"%SystemRoot%\Fonts")];

        Assert.True((await kit.Inspect().RunAsync(TestContext.Current.CancellationToken)).Succeeded);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_ProfileNotVerifiableWithHiveLoaded_RedirectedWithoutDeleting()
    {
        // Scostamento (c) del piano 071: hive caricato ma profilo rifiutato dal localizzatore → profile-redirected.
        using var kit = new CleanupStepKit();
        kit.Locator.Profile = () => null;
        kit.Hive.Values = [new UserHiveValue(ShellFolders, "AppData", @"%USERPROFILE%\AppData\Roaming")];

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), result);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_RedirectedToGamesDisk_NothingDeletedOutside()
    {
        using var kit = new CleanupStepKit();
        var outside = kit.Temp.Combine("Games");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "save.dat"), "x");
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0);
        kit.Hive.Values = [new UserHiveValue("Environment", "TEMP", outside)];

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), result);
        Assert.True(File.Exists(Path.Combine(outside, "save.dat")));
        var warning = Assert.Single(kit.Logs.GetSnapshot(), r => r.Id.Id == 1614);
        Assert.Contains("TEMP", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(outside, warning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_HiveNotLoaded_SucceedsWithInformation()
    {
        using var kit = new CleanupStepKit();
        kit.Hive.Values = null;

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Contains(kit.Logs.GetSnapshot(), r => r.Id.Id == 1613 && r.Level == Microsoft.Extensions.Logging.LogLevel.Information);
        Assert.Equal(0, kit.Locator.Calls);
    }

    // ---- Piano 078, par. 5.1 (I-3): controllo mirato delle variabili e delle cartelle di sistema. ----

    private const string UserShellFolders = InspectProfileRedirectionsStep.UserShellFoldersKey;

    private const string SystemShellFolders = InspectProfileRedirectionsStep.ShellFoldersKey;

    private const string EnvKey = InspectProfileRedirectionsStep.EnvironmentKey;

    /// <summary>Kit con profilo in <c>Temp\Users\Cliente</c> e cartella pubblica in <c>Temp\Users\Public</c>.</summary>
    private static (CleanupStepKit Kit, string Profile, string Public) ArrangeWithPublic(params UserHiveValue[] values)
    {
        var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        var publicDirectory = kit.Temp.Combine(@"Users\Public");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => new Underdome.Agent.Identity.ClientProfile(profile, publicDirectory, false, AgentUnit.T0);
        kit.Hive.Values = [.. values];
        return (kit, profile, publicDirectory);
    }

    public static TheoryData<string, string> IgnoredEnvironmentValues => new()
    {
        { "Path", @"D:\Games\bin;C:\Users\c\AppData\Local\Microsoft\WindowsApps" },
        { "OneDrive", @"D:\x" },
        { "GAME_HOME", @"\\srv\g" },
        { "PATH", @"\\srv\tools;D:\bin" },
        { "USERNAME", @"D:\NonUnPercorso" },
        { "LOGONSERVER", @"\\altro" },
    };

    [Theory]
    [Trait("Req", "SC-06")]
    [MemberData(nameof(IgnoredEnvironmentValues))]
    public async Task Run_EnvironmentOutsideCheckedList_Ignored(string name, string value)
    {
        using var kit = Arrange(new UserHiveValue(EnvKey, name, value));

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Success, result);
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Id.Id == 1614);
    }

    public static TheoryData<string, string, string, bool> CheckedValues => new()
    {
        // Chiave, nome, valore ("{P}" = cartella del profilo, "{U}" = cartella pubblica), dentro.
        { EnvKey, "TEMP", @"D:\t", false },
        { EnvKey, "APPDATA", @"%USERPROFILE%\AppData\Roaming", true },
        { EnvKey, "TMP", @"{P}\AppData\Local\Temp;D:\x", false },
        { EnvKey, "TMP", @"{P}\AppData\Local\Temp", true },
        { EnvKey, "temp", @"%TEMP%", true },
        { EnvKey, "LOCALAPPDATA", @"\\srv\l", false },
        { EnvKey, "USERPROFILE", string.Empty, false },
        { EnvKey, "USERPROFILE", @"{P}\..\Altro", false },
        { EnvKey, "HOMEPATH", @"\Games", false },
        { EnvKey, "PUBLIC", @"D:\Pub", false },
        { EnvKey, "PUBLIC", @"{U}", true },
        { EnvKey, "HOMESHARE", @"\\srv\h", false },
        { EnvKey, "HOMESHARE", string.Empty, true },
        { UserShellFolders, "Personal", @"D:\Doc", false },
        { UserShellFolders, "Personal", @"%USERPROFILE%\Documents", true },
        { SystemShellFolders, "Personal", @"D:\Doc", false },
    };

    [Theory]
    [Trait("Req", "SC-06")]
    [MemberData(nameof(CheckedValues))]
    public async Task Run_CheckedValue_RedirectedOnlyOutsideProfile(string key, string name, string template, bool contained)
    {
        var (kit, profile, publicDirectory) = ArrangeWithPublic();
        using var _ = kit;
        var value = template.Replace("{P}", profile, StringComparison.Ordinal).Replace("{U}", publicDirectory, StringComparison.Ordinal);
        kit.Hive.Values = [new UserHiveValue(key, name, value)];

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(contained ? CleanupStepResult.Success : CleanupStepResult.Failure("profile-redirected"), result);
        if (!contained)
        {
            var warning = Assert.Single(kit.Logs.GetSnapshot(), r => r.Id.Id == 1614);
            Assert.Contains(name, warning.Message, StringComparison.OrdinalIgnoreCase);
        }

        // Criterio 8 (AG-12): nessun valore del registro nel log.
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => value.Length > 0 && r.Message.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [Trait("Req", "SC-06")]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public async Task Run_HomeDriveAndHomePath_CheckedTogether(bool withDrive, bool withPath, bool inside)
    {
        var (kit, profile, _) = ArrangeWithPublic();
        using var __ = kit;
        var drive = Path.GetPathRoot(profile)!.TrimEnd('\\');
        var values = new List<UserHiveValue>();
        if (withDrive)
        {
            values.Add(new UserHiveValue(EnvKey, "HOMEDRIVE", drive));
        }

        if (withPath)
        {
            values.Add(new UserHiveValue(EnvKey, "HOMEPATH", inside ? profile[drive.Length..] : @"\Games"));
        }

        kit.Hive.Values = values;

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(inside ? CleanupStepResult.Success : CleanupStepResult.Failure("profile-redirected"), result);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_HomeDriveOnOtherDisk_Redirected()
    {
        var (kit, profile, _) = ArrangeWithPublic();
        using var __ = kit;
        var otherDrive = char.ToUpperInvariant(profile[0]) == 'Z' ? "Y:" : "Z:";
        kit.Hive.Values = [new UserHiveValue(EnvKey, "HOMEDRIVE", otherDrive)];

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), await kit.Inspect().RunAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Message.Contains(otherDrive, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_PublicWithoutDerivedPublicDirectory_Redirected()
    {
        // Senza la cartella pubblica ricavata (piano 070) PUBLIC non e' verificabile.
        using var kit = Arrange(new UserHiveValue(EnvKey, "PUBLIC", @"C:\Users\Public"));

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), await kit.Inspect().RunAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [Trait("Req", "SC-06")]
    [InlineData(SystemShellFolders, true)]
    [InlineData(UserShellFolders, false)]
    public async Task Run_FontsException_OnlyInShellFolders(string key, bool allowed)
    {
        using var kit = new CleanupStepKit();
        var profile = kit.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        kit.Locator.Profile = () => CleanupStepKit.Profile(profile, AgentUnit.T0);
        kit.Hive.Values = [new UserHiveValue(key, "Fonts", Path.Combine(kit.Folders.Windows, "Fonts"))];

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(allowed ? CleanupStepResult.Success : CleanupStepResult.Failure("profile-redirected"), result);
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Run_MixedValues_EveryRedirectedValueLoggedByNameOnly()
    {
        using var kit = Arrange(
            new UserHiveValue(EnvKey, "Path", @"D:\Giochi\bin"),
            new UserHiveValue(EnvKey, "TEMP", @"D:\tmp"),
            new UserHiveValue(UserShellFolders, "Desktop", @"D:\Desk"));

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), result);
        var warnings = kit.Logs.GetSnapshot().Where(r => r.Id.Id == 1614).Select(r => r.Message).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, m => m.Contains("TEMP", StringComparison.Ordinal));
        Assert.Contains(warnings, m => m.Contains("Desktop", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, m => m.Contains("Path", StringComparison.Ordinal) || m.Contains(@"D:\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "SC-06")]
    public void CheckedEnvironmentVariables_ClosedList()
    {
        Assert.Equal(
            ["APPDATA", "HOMEDRIVE", "HOMEPATH", "HOMESHARE", "LOCALAPPDATA", "PUBLIC", "TEMP", "TMP", "USERPROFILE"],
            InspectProfileRedirectionsStep.CheckedEnvironmentVariables.Order(StringComparer.Ordinal));
    }

    // ---- Piano 078, par. 5.2 (I-3): salto del controllo chiesto dal gestore. ----

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public async Task Run_SkipRequested_NoHiveReadWarningWithCommandId()
    {
        using var kit = Arrange(new UserHiveValue(EnvKey, "TEMP", @"D:\t"));
        var commandId = Guid.NewGuid();
        kit.RunState.RequestRedirectionCheckSkip(commandId);
        kit.RunState.BeginCleanup(AgentUnit.T0);

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Success, result);
        Assert.Equal(0, kit.Hive.Calls);
        Assert.Equal(0, kit.Locator.Calls);
        var warning = Assert.Single(kit.Logs.GetSnapshot(), r => r.Id.Id == 1635);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, warning.Level);
        Assert.Contains(commandId.ToString(), warning.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Id.Id == 1614);
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-01")]
    public async Task Run_SkipRequestedButGuardRejects_ClientAccountRejectedBeforeSkip()
    {
        using var kit = Arrange(new UserHiveValue(EnvKey, "TEMP", @"D:\t"));
        kit.Wts.Add(1, "Cliente", WtsSessionState.Active);
        kit.Groups.Result = (_, _) => Underdome.Agent.Identity.ClientGroupCheck.Administrator;
        kit.RunState.RequestRedirectionCheckSkip(Guid.NewGuid());
        kit.RunState.BeginCleanup(AgentUnit.T0);

        var result = await kit.Inspect().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepResult.Failure("client-account-rejected"), result);
        Assert.Equal(0, kit.Hive.Calls);
        Assert.DoesNotContain(kit.Logs.GetSnapshot(), r => r.Id.Id == 1635);
    }

    [Fact]
    [Trait("Req", "D-22")]
    public async Task Run_SkipRequestedButCleanupNotBegun_CheckStillDone()
    {
        // Il salto vale solo dopo BeginCleanup (pulizia partita davvero).
        using var kit = Arrange(new UserHiveValue(EnvKey, "TEMP", @"D:\t"));
        kit.RunState.RequestRedirectionCheckSkip(Guid.NewGuid());

        Assert.Equal(CleanupStepResult.Failure("profile-redirected"), await kit.Inspect().RunAsync(TestContext.Current.CancellationToken));
    }
}
