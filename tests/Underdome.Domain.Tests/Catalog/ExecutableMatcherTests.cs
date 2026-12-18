using Underdome.Domain.Catalog;

namespace Underdome.Domain.Tests.Catalog;

// Req: AG-09, TR-03 - forme ammesse dei matcher degli eseguibili e confronto con i processi (piano 034, par. 5.3; Q65).
public sealed class ExecutableMatcherTests
{
    [Theory]
    [Trait("Req", "AG-09")]
    [InlineData("FortniteClient-Win64-Shipping.exe", ExecutableMatcherKind.FileName)]
    [InlineData("League of Legends.EXE", ExecutableMatcherKind.FileName)]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", ExecutableMatcherKind.FullPath)]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", ExecutableMatcherKind.FullPath)]
    [InlineData(@"D:\Games\Fort\", ExecutableMatcherKind.Folder)]
    [InlineData(@"d:\games\", ExecutableMatcherKind.Folder)]
    public void TryParse_ValidForms_ReturnsMatcherOfExpectedKind(string raw, ExecutableMatcherKind expected)
    {
        Assert.True(ExecutableMatcher.TryParse(raw, out var matcher, out var error));
        Assert.Null(error);
        Assert.NotNull(matcher);
        Assert.Equal(expected, matcher.Kind);
        Assert.Equal(raw, matcher.Value);
        Assert.Equal(expected != ExecutableMatcherKind.FileName, matcher.RequiresPath);
    }

    [Theory]
    [Trait("Req", "AG-09")]
    [InlineData(@"*.exe")]
    [InlineData(@"Fortnite?.exe")]
    [InlineData(@"D:\Games\*\a.exe")]
    [InlineData(@"..\a.exe")]
    [InlineData(@".\a.exe")]
    [InlineData(@"D:\Games\..\a.exe")]
    [InlineData(@"D:\Games\.\a.exe")]
    [InlineData(@"\\srv\a.exe")]
    [InlineData(@"\\?\C:\a.exe")]
    [InlineData(@"C:\a.exe:ads")]
    [InlineData(@"C:\a.exe:ads.exe")]
    [InlineData(@"C:a.exe")]
    [InlineData(@"C:\Games\\a.exe")]
    [InlineData(@"D:/Games/a.exe")]
    [InlineData(@"\Games\a.exe")]
    [InlineData(@"a.txt")]
    [InlineData(@"C:\Games\a.txt")]
    [InlineData(@".exe")]
    [InlineData(@"a<b.exe")]
    [InlineData(@"a|b.exe")]
    [InlineData("a\"b.exe")]
    [InlineData("a\tb.exe")]
    [InlineData(@" a.exe")]
    [InlineData(@"a.exe ")]
    [InlineData(@"D:\Games \a.exe")]
    [InlineData(@"D:\Games.\a.exe")]
    [InlineData(@"D:\Games")]
    [InlineData(@"")]
    [InlineData(@"   ")]
    [InlineData(null)]
    public void TryParse_InvalidForms_ReturnsFalseWithError(string? raw)
    {
        Assert.False(ExecutableMatcher.TryParse(raw, out var matcher, out var error));
        Assert.Null(matcher);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    [Trait("Req", "AG-09")]
    public void TryParse_LongerThan260Characters_IsRejected()
    {
        var tooLong = new string('a', 257) + ".exe"; // 261
        Assert.Equal(261, tooLong.Length);
        Assert.False(ExecutableMatcher.TryParse(tooLong, out _, out _));

        var atLimit = new string('a', 256) + ".exe"; // 260
        Assert.True(ExecutableMatcher.TryParse(atLimit, out _, out _));
    }

    [Theory]
    [Trait("Req", "TR-03")]
    [Trait("Req", "AG-09")]
    [InlineData("FortniteClient-Win64-Shipping.exe", "fortniteclient-win64-shipping.EXE", null, true)]
    [InlineData("FortniteClient-Win64-Shipping.exe", "FortniteClient-Win64-Shipping.exe", @"D:\x\FortniteClient-Win64-Shipping.exe", true)]
    [InlineData("FortniteClient-Win64-Shipping.exe", "FortniteLauncher.exe", null, false)]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", "League of Legends.exe", @"d:\GAMES\lol\game\league of legends.EXE", true)]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", "League of Legends.exe", @"D:\Games\LoL\Other\League of Legends.exe", false)]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", "League of Legends.exe", @"D:/Games/LoL/Game/League of Legends.exe", true)]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", "League of Legends.exe", @"\\?\D:\Games\LoL\Game\League of Legends.exe", true)]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", "League of Legends.exe", null, false)]
    [InlineData(@"D:\Games\Fort\", "a.exe", @"D:\Games\Fortnite\a.exe", false)]
    [InlineData(@"D:\Games\Fort\", "a.exe", @"D:\Games\Fort\bin\a.exe", true)]
    [InlineData(@"D:\Games\Fort\", "a.exe", @"d:\games\fort\A.EXE", true)]
    [InlineData(@"D:\Games\Fort\", "a.dll", @"D:\Games\Fort\a.dll", false)]
    [InlineData(@"D:\Games\Fort\", "a.exe", @"D:\Games\Fort\..\Other\a.exe", false)]
    [InlineData(@"D:\Games\Fort\", "a.exe", null, false)]
    [InlineData(@"D:\Games\Fort\", "Fort", @"D:\Games\Fort", false)]
    public void Matches_ComparesCaseInsensitivelyWithFolderBoundaries(
        string raw, string processFileName, string? processFullPath, bool expected)
    {
        Assert.True(ExecutableMatcher.TryParse(raw, out var matcher, out _));

        Assert.Equal(expected, matcher.Matches(processFileName, processFullPath));
    }

    // qa (piano 034, D-34): la cartella puo' essere la radice di un'unita'; ogni .exe sotto quell'unita' corrisponde, launcher
    // compresi, mai un'altra unita' ne' un percorso con segmenti relativi.
    [Theory]
    [Trait("Req", "D-34")]
    [Trait("Req", "AG-09")]
    [InlineData(@"D:\", "a.exe", @"D:\a.exe", true)]
    [InlineData(@"D:\", "FortniteClient-Win64-Shipping.exe", @"d:\games\Fortnite\FortniteClient-Win64-Shipping.EXE", true)]
    [InlineData(@"D:\", "EpicGamesLauncher.exe", @"D:\Epic\Launcher\EpicGamesLauncher.exe", true)]
    [InlineData(@"d:\", "a.exe", @"D:\Games\a.exe", true)]
    [InlineData(@"D:\", "a.exe", @"E:\Games\a.exe", false)]
    [InlineData(@"D:\", "a.exe", @"C:\D\a.exe", false)]
    [InlineData(@"D:\", "a.dll", @"D:\Games\a.dll", false)]
    [InlineData(@"D:\", "a.exe", @"D:\Games\..\a.exe", false)]
    [InlineData(@"D:\", "a.exe", null, false)]
    public void Matches_DriveRootFolder_EveryExeOnThatDriveOnly(string raw, string processFileName, string? processFullPath, bool expected)
    {
        Assert.True(ExecutableMatcher.TryParse(raw, out var matcher, out var error), error);
        Assert.Equal(ExecutableMatcherKind.Folder, matcher.Kind);
        Assert.True(matcher.RequiresPath);

        Assert.Equal(expected, matcher.Matches(processFileName, processFullPath));
    }

    [Theory]
    [Trait("Req", "AG-09")]
    [InlineData("a.exe", "", null)]
    [InlineData(@"D:\a.exe", "a.exe", "")]
    [InlineData(@"D:\", "a.exe", "   ")]
    public void Matches_EmptyInputs_ReturnFalseWithoutThrowing(string raw, string processFileName, string? processFullPath)
    {
        Assert.True(ExecutableMatcher.TryParse(raw, out var matcher, out _));

        Assert.False(matcher.Matches(processFileName, processFullPath));
    }
}
