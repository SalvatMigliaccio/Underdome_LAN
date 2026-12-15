using Underdome.Agent.Catalog;
using Underdome.Agent.Processes;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Tests.Processes;

// Req: AG-09, D-34, AG-11 - piano 044, criterio 6 (funzione pura).
public sealed class CatalogProcessMatcherTests
{
    private static CachedCatalogItem Cached(AgentCatalogItem item) =>
        new(item, CatalogStore.ParseMatchers(item.ExecutableMatchers), true, AgentUnit.T0);

    [Fact]
    [Trait("Req", "AG-09")]
    public void FileName_MatchesCaseInsensitive_WithoutReadingPath()
    {
        var fortnite = Cached(ProcessSamples.Fortnite);
        var matcher = new CatalogProcessMatcher([fortnite]);
        var reads = 0;

        Assert.Same(fortnite, matcher.Match("fortniteclient-win64-shipping.EXE", () => { reads++; return null; }));
        Assert.Null(matcher.Match("notepad.exe", () => { reads++; return null; }));
        Assert.Equal(0, reads);
        Assert.False(matcher.UsesPaths);
    }

    [Theory]
    [Trait("Req", "AG-09")]
    [InlineData(@"D:\Games\LoL\Game\League of Legends.exe", true)]
    [InlineData(@"D:\Games\LoLX\Game\League of Legends.exe", false)]
    [InlineData(null, false)]
    public void FullPathAndFolder_MatchOnlyWithReadablePath(string? path, bool expected)
    {
        var lol = Cached(CatalogSamples.Item("LoL", launchCommand: @"D:\Games\LoL\lol.exe", matchers: [@"D:\Games\LoL\"]));
        var full = Cached(CatalogSamples.Item("Full", launchCommand: @"D:\Games\F\f.exe", matchers: [@"D:\Games\F\f.exe"]));
        var matcher = new CatalogProcessMatcher([lol, full]);

        Assert.Equal(expected, matcher.Match("League of Legends.exe", () => path) is not null);
        Assert.Same(full, matcher.Match("f.exe", () => @"D:\Games\F\f.exe"));
        Assert.Null(matcher.Match("f.exe", () => @"D:\Other\f.exe"));
    }

    [Fact]
    [Trait("Req", "AG-09")]
    public void FolderMatcher_UnreadablePath_NoMatch()
    {
        // Caso del piano: cartella D:\Games\Fortnite\ e processo con percorso illeggibile (accesso negato).
        var item = Cached(CatalogSamples.Item("Fortnite", launchCommand: @"D:\Games\Fortnite\f.exe", matchers: [@"D:\Games\Fortnite\"]));
        var matcher = new CatalogProcessMatcher([item]);

        Assert.Null(matcher.Match("FortniteClient-Win64-Shipping.exe", () => null));
    }

    [Fact]
    [Trait("Req", "D-34")]
    public void DriveRootFolder_GameWinsOverLauncherInstalledThere()
    {
        var games = Cached(CatalogSamples.Item("Giochi su D:", launchCommand: @"D:\Games\x.exe", matchers: [@"D:\"]));
        var steam = Cached(CatalogSamples.Item("Steam", launchCommand: @"D:\Steam\steam.exe", kind: CatalogItemKind.Launcher, matchers: ["steam.exe"]));
        var matcher = new CatalogProcessMatcher([steam, games]);

        Assert.Same(games, matcher.Match("steam.exe", () => @"D:\Steam\steam.exe"));
        Assert.Same(steam, matcher.Match("steam.exe", () => @"C:\Steam\steam.exe"));
        Assert.Null(matcher.Match("notepad.exe", () => @"C:\Windows\notepad.exe"));
    }

    [Fact]
    [Trait("Req", "AG-09")]
    public void GameByName_PreferredOverLauncherByName_PathReadAtMostOnce()
    {
        var game = Cached(CatalogSamples.Item("Gioco", matchers: ["same.exe"]));
        var app = Cached(CatalogSamples.Item("App", launchCommand: @"C:\A\a.exe", kind: CatalogItemKind.App, matchers: ["same.exe", @"C:\A\"]));
        var gamePath = Cached(CatalogSamples.Item("Gioco cartella", launchCommand: @"E:\G\g.exe", matchers: [@"E:\G\"]));
        var matcher = new CatalogProcessMatcher([app, game, gamePath]);
        var reads = 0;

        Assert.Same(game, matcher.Match("same.exe", () => { reads++; return @"C:\A\same.exe"; }));
        Assert.Same(app, matcher.Match("other.exe", () => { reads++; return @"C:\A\other.exe"; }));
        Assert.Equal(1, reads);
    }
}
