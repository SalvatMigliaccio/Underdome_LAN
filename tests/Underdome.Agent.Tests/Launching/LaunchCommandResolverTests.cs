using Underdome.Agent.Launching;
using Underdome.Agent.Tests.Support;

namespace Underdome.Agent.Tests.Launching;

// Req: AG-07, SC-03, SC-01 - piano 044, criterio 2 (registro finto, Q62 proposta A).
public sealed class LaunchCommandResolverTests
{
    private const string SteamExe = @"C:\Program Files (x86)\Steam\steam.exe";
    private const string Link = "steam://rungameid/1172470";

    private static (LaunchCommandResolver Resolver, FakeHandlerRegistry Registry, FakeFileProbe Files) Create()
    {
        var registry = new FakeHandlerRegistry();
        var files = new FakeFileProbe();
        files.Files.Add(SteamExe);
        files.Files.Add(@"C:\Windows\System32\rundll32.exe");
        files.Files.Add(@"C:\Windows\System32\cmd.exe");
        return (new LaunchCommandResolver(registry, files, AgentUnit.Options()), registry, files);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void SteamLink_HklmHandlerWithQuotedPercentOne_LinkSubstitutedInQuotes()
    {
        var (resolver, registry, _) = Create();
        registry.Machine["steam"] = "\"" + SteamExe + "\" -- \"%1\"";

        var result = resolver.Resolve(CatalogSamples.Item("Steam game", launchCommand: Link));

        Assert.True(result.IsSuccess);
        Assert.Equal(SteamExe, result.ExecutablePath);
        Assert.Equal("-- \"" + Link + "\"", result.Arguments);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void HandlerWithoutPercentOne_LinkAppendedInQuotes()
    {
        var (resolver, registry, _) = Create();
        registry.Machine["steam"] = "\"" + SteamExe + "\" -silent";

        var result = resolver.Resolve(CatalogSamples.Item("Steam game", launchCommand: Link));

        Assert.True(result.IsSuccess);
        Assert.Equal("-silent \"" + Link + "\"", result.Arguments);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void UnquotedHandlerWithBarePercentOne_Split()
    {
        var (resolver, registry, files) = Create();
        files.Files.Add(@"C:\Riot Games\Riot Client\RiotClientServices.exe");
        registry.Machine["riotclient"] = @"C:\Riot Games\Riot Client\RiotClientServices.exe %1";

        var result = resolver.Resolve(CatalogSamples.Item("LoL", launchCommand: "riotclient://launch/league_of_legends"));

        Assert.True(result.IsSuccess);
        Assert.Equal(@"C:\Riot Games\Riot Client\RiotClientServices.exe", result.ExecutablePath);
        Assert.Equal("\"riotclient://launch/league_of_legends\"", result.Arguments);
    }

    [Theory]
    [Trait("Req", "SC-03")]
    [InlineData(@"rundll32.exe url.dll,FileProtocolHandler %1")]
    [InlineData(@"C:\Windows\System32\rundll32.exe url.dll,FileProtocolHandler %1")]
    [InlineData(@"""C:\Windows\System32\cmd.exe"" /c start %1")]
    [InlineData(@"""C:\Steam\missing.exe"" ""%1""")]
    [InlineData(@"""%ProgramFiles%\Steam\steam.exe"" ""%1""")]
    [InlineData(@"\\server\share\steam.exe %1")]
    [InlineData("not a command")]
    public void ForbiddenRelativeMissingOrUncHandler_Rejected(string handler)
    {
        var (resolver, registry, _) = Create();
        registry.Machine["steam"] = handler;

        var result = resolver.Resolve(CatalogSamples.Item("Steam game", launchCommand: Link));

        Assert.False(result.IsSuccess);
        Assert.Equal(LaunchResolveFailure.HandlerInvalid, result.Failure);
        Assert.Equal("steam", result.Scheme);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void HandlerOnlyInCurrentUserHive_NeverRead_Rejected()
    {
        var (resolver, registry, _) = Create();
        registry.UserOnly["steam"] = "\"" + SteamExe + "\" \"%1\"";

        var result = resolver.Resolve(CatalogSamples.Item("Steam game", launchCommand: Link));

        Assert.False(result.IsSuccess);
        Assert.Equal(LaunchResolveFailure.HandlerInvalid, result.Failure);
        Assert.Equal(["steam"], registry.Reads);
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [InlineData("https://example.com/game")]
    [InlineData("steam://run/\"1\"")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    public void NotAllowedSchemeOrCommand_RejectedWithoutReadingRegistry(string command)
    {
        var (resolver, registry, _) = Create();
        registry.Machine["steam"] = "\"" + SteamExe + "\" \"%1\"";

        var result = resolver.Resolve(CatalogSamples.Item("X", launchCommand: command));

        Assert.False(result.IsSuccess);
        Assert.Equal(LaunchResolveFailure.InvalidCommand, result.Failure);
        Assert.Empty(registry.Reads);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void SchemeRemovedFromConfiguration_Rejected()
    {
        var registry = new FakeHandlerRegistry();
        registry.Machine["steam"] = "\"" + SteamExe + "\" \"%1\"";
        var files = new FakeFileProbe();
        files.Files.Add(SteamExe);
        var options = AgentUnit.Options(o => o.Launch.AllowedSchemes.Remove("steam"));
        var resolver = new LaunchCommandResolver(registry, files, options);

        Assert.Equal(LaunchResolveFailure.InvalidCommand, resolver.Resolve(CatalogSamples.Item("S", launchCommand: Link)).Failure);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public void Executable_ExistingWithArguments_StartedAsIs_MissingRejected()
    {
        var (resolver, _, files) = Create();
        files.Files.Add(@"D:\Games\RL\RocketLeague.exe");

        var ok = resolver.Resolve(CatalogSamples.Item("RL", launchCommand: @"D:\Games\RL\RocketLeague.exe", arguments: "-nomovie -high"));
        var missing = resolver.Resolve(CatalogSamples.Item("X", launchCommand: @"D:\Games\X\x.exe"));

        Assert.True(ok.IsSuccess);
        Assert.Equal(@"D:\Games\RL\RocketLeague.exe", ok.ExecutablePath);
        Assert.Equal("-nomovie -high", ok.Arguments);
        Assert.Equal(LaunchResolveFailure.InvalidCommand, missing.Failure);
    }
}
