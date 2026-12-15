using Underdome.Agent.Catalog;
using Underdome.Agent.Closing;
using Underdome.Agent.Processes;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Tests.Closing;

// Req: AG-10, SC-01 - piano 045, criterio 1: si chiudono solo processi della sessione del cliente associati alle voci, ai
// launcher noti o avviati dall'agente; mai la shell, WebView2 o processi di Windows.
public sealed class ClosableProcessSelectorTests
{
    private const int ClientSession = 1;
    private const int ShellPid = 300;
    private const int AgentPid = 400;

    private static readonly CachedCatalogItem RocketLeague = Cached(ProcessSamples.RocketLeague);

    [Fact]
    [Trait("Req", "AG-10")]
    [Trait("Req", "SC-01")]
    public void CloseAll_OnlyCatalogLauncherAndAgentLaunchedInClientSession()
    {
        ProcessEntry[] processes =
        [
            new(100, "RocketLeague.exe", ClientSession),
            new(101, "steam.exe", ClientSession),
            new(ShellPid, "Underdome.Shell.exe", ClientSession),
            new(102, "msedgewebview2.exe", ClientSession),
            new(103, "explorer.exe", ClientSession),
            new(104, "RocketLeague.exe", 0),
            new(105, "SteamHelperOfTheLink.exe", ClientSession),
            new(106, "notepad.exe", ClientSession),
            new(AgentPid, "testhost.exe", ClientSession),
        ];
        var input = Input(processes, new Dictionary<int, string> { [105] = "SteamHelperOfTheLink.exe" });

        var selected = Selector().SelectAll(input, [RocketLeague]);

        Assert.Equal([100, 101, 105], selected.Select(p => p.ProcessId).Order());
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseAll_PidReusedByAnotherImage_NotTreatedAsAgentLaunched()
    {
        var input = Input([new(105, "notepad.exe", ClientSession)], new Dictionary<int, string> { [105] = "SteamHelperOfTheLink.exe" });

        Assert.Empty(Selector().SelectAll(input, [RocketLeague]));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    [Trait("Req", "SC-01")]
    public void CloseAll_CatalogMatcherOnWindowsOrShellProcess_StillNeverSelected()
    {
        // Anche un matcher del catalogo sbagliato non fa mai chiudere shell, WebView2 o Explorer.
        var bad = Cached(CatalogSamples.Item("Sbagliata", matchers: ["explorer.exe", "msedgewebview2.exe", "Underdome.Shell.exe"]));
        ProcessEntry[] processes =
        [
            new(102, "msedgewebview2.exe", ClientSession),
            new(103, "explorer.exe", ClientSession),
            new(110, "Underdome.Shell.exe", ClientSession),
        ];

        Assert.Empty(Selector().SelectAll(Input(processes), [bad]));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseItem_OnlyProcessesOfThatItem()
    {
        var discord = Cached(ProcessSamples.Discord);
        ProcessEntry[] processes =
        [
            new(100, "RocketLeague.exe", ClientSession),
            new(101, "Discord.exe", ClientSession),
            new(102, "Discord.exe", ClientSession),
            new(103, "steam.exe", ClientSession),
        ];

        var selected = Selector().SelectItem(Input(processes), [RocketLeague, discord], discord);

        Assert.Equal([101, 102], selected.Select(p => p.ProcessId).Order());
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void CloseItem_LauncherWithoutMatchers_ExecutableNameOrLauncherProcessNames()
    {
        var exeApp = Cached(CatalogSamples.Item("Blocco note", launchCommand: @"C:\Tools\Notes\notes.exe", kind: CatalogItemKind.App, matchers: [], row: "apps"));
        var steam = Cached(CatalogSamples.Item("Steam", launchCommand: "steam://open/main", kind: CatalogItemKind.Launcher, matchers: [], row: "launchers")
            with { Launcher = CatalogLauncher.Steam });
        ProcessEntry[] processes =
        [
            new(100, "notes.exe", ClientSession),
            new(101, "steam.exe", ClientSession),
            new(102, "RocketLeague.exe", ClientSession),
        ];
        var catalog = new[] { RocketLeague, exeApp, steam };

        Assert.Equal([100], Selector().SelectItem(Input(processes), catalog, exeApp).Select(p => p.ProcessId));
        Assert.Equal([101], Selector().SelectItem(Input(processes), catalog, steam).Select(p => p.ProcessId));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public void ShellImageName_FromConfiguration_IsProtected()
    {
        var selector = new ClosableProcessSelector(AgentUnit.Options(o => o.Shell.ExecutablePath = @"C:\Program Files\Underdome\Custom\MyShell.exe"));
        var custom = Cached(CatalogSamples.Item("Shell", matchers: ["MyShell.exe"]));

        Assert.Empty(selector.SelectAll(Input([new(120, "MyShell.exe", ClientSession)]), [custom]));
    }

    internal static CachedCatalogItem Cached(AgentCatalogItem item) => CatalogItemValidator.Validate(item).Item!;

    private static ClosableProcessSelector Selector() => new(AgentUnit.Options());

    private static ClosableSelectionInput Input(ProcessEntry[] processes, IReadOnlyDictionary<int, string>? launched = null) =>
        new(processes, ClientSession, ShellPid, AgentPid, launched ?? new Dictionary<int, string>(), _ => null);
}
