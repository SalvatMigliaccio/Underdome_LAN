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
}
