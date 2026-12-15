using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Processes;

// Req: TR-03, AG-09, D-07, TR-04 - piano 044, criteri 3, 4, 5 (snapshot finto, journal reale).
public sealed class ProcessMonitorTests
{
    private const string FortniteExe = "FortniteClient-Win64-Shipping.exe";

    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "AG-09")]
    public async Task FirstGameThenSecondGameThenRestart_OneFirstGameStarted_InGame_NoSecondFirstAfterRestart()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite, ProcessSamples.RocketLeague);
        var ct = TestContext.Current.CancellationToken;

        // Giro 1: nessun gioco.
        kit.Processes.Add("explorer.exe");
        await kit.ScanAsync();
        Assert.Empty(await kit.GameEventsAsync());

        // Giro 2: Fortnite con due processi → un solo FirstGameStarted, stato InGame con TimeStartedAt.
        kit.Unit.Time.Advance(TimeSpan.FromMinutes(10));
        kit.Processes.Add(FortniteExe);
        kit.Processes.Add(FortniteExe);
        await kit.ScanAsync();
        var first = Assert.Single(await kit.GameEventsAsync());
        Assert.Equal(AgentEventType.FirstGameStarted, first.Type);
        Assert.Equal(AgentUnit.T0.AddMinutes(10), first.OccurredAt);
        var payload = Assert.IsType<GamePayload>(first.Payload);
        Assert.Equal(ProcessKit.SessionId, payload.SessionId);
        Assert.Equal(ProcessSamples.Fortnite.Id, payload.CatalogItemId);
        Assert.Equal(FortniteExe, payload.ProcessName);
        var local = await kit.Unit.State.GetAsync(ct);
        Assert.Equal(StationState.InGame, local.State);
        Assert.Equal(AgentUnit.T0.AddMinutes(10), local.TimeStartedAt);

        // Giro 3: Rocket League → GameStarted.
        kit.Processes.Add("RocketLeague.exe");
        await kit.ScanAsync();
        var events = await kit.GameEventsAsync();
        Assert.Equal([AgentEventType.FirstGameStarted, AgentEventType.GameStarted], events.Select(e => e.Type));
        Assert.Equal(ProcessSamples.RocketLeague.Id, Assert.IsType<GamePayload>(events[1].Payload).CatalogItemId);

        // Riavvio dell'agente con Fortnite ancora aperto: nessun secondo FirstGameStarted.
        kit.Restart();
        await kit.ScanAsync();
        events = await kit.GameEventsAsync();
        Assert.Single(events, e => e.Type == AgentEventType.FirstGameStarted);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    public async Task RestartBetweenEventAndState_StateRecomposedFromJournal_NoSecondFirstGame()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        var ct = TestContext.Current.CancellationToken;

        // Crash simulato: l'evento è nel journal ma lo stato è ancora SessionOpen senza TimeStartedAt.
        await kit.Unit.Journal.AppendEventAsync(
            AgentEventType.FirstGameStarted, new GamePayload(ProcessKit.SessionId, ProcessSamples.Fortnite.Id, FortniteExe), AgentUnit.T0.AddMinutes(3), ct);
        var state = kit.Restart();
        kit.Processes.Add(FortniteExe);
        await kit.ScanAsync();

        var events = await kit.GameEventsAsync();
        Assert.Equal([AgentEventType.FirstGameStarted, AgentEventType.GameStarted], events.Select(e => e.Type));
        var local = await state.GetAsync(ct);
        Assert.Equal(StationState.InGame, local.State);
        Assert.Equal(AgentUnit.T0.AddMinutes(3), local.TimeStartedAt);
    }

    [Fact]
    [Trait("Req", "AG-09")]
    public async Task GameMissingOneRoundThenBack_NoEvent_MissingTwoRounds_GameStopped()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        var pid = kit.Processes.Add(FortniteExe);
        await kit.ScanAsync();

        kit.Processes.Remove(pid);
        await kit.ScanAsync();
        pid = kit.Processes.Add(FortniteExe);
        await kit.ScanAsync();
        Assert.Equal([AgentEventType.FirstGameStarted], (await kit.GameEventsAsync()).Select(e => e.Type));

        kit.Processes.Remove(pid);
        await kit.ScanAsync();
        Assert.Equal([AgentEventType.FirstGameStarted], (await kit.GameEventsAsync()).Select(e => e.Type));
        await kit.ScanAsync();
        var events = await kit.GameEventsAsync();
        Assert.Equal([AgentEventType.FirstGameStarted, AgentEventType.GameStopped], events.Select(e => e.Type));
        Assert.Equal(ProcessSamples.Fortnite.Id, Assert.IsType<GamePayload>(events[1].Payload).CatalogItemId);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "D-07")]
    public async Task LauncherAndAppRunning_NoGameEvents_TimeNotStarted_HeartbeatShowsLauncher()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite, ProcessSamples.Epic, ProcessSamples.Discord);
        using var foreground = new Underdome.Agent.Processes.ForegroundTracker(kit.View, kit.Shell, kit.Notifier);
        kit.Processes.Add("EpicGamesLauncher.exe");
        kit.Processes.Add("Discord.exe");

        await kit.ScanAsync();
        await kit.ScanAsync();

        Assert.Empty(await kit.GameEventsAsync());
        var local = await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.SessionOpen, local.State);
        Assert.Null(local.TimeStartedAt);
        Assert.Equal(ProcessSamples.Epic.Id, foreground.RunningCatalogItemId);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    public async Task GameStartedFromInsideLauncherWithoutLaunchItem_FirstGameStarted()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite, ProcessSamples.Epic);
        kit.Processes.Add("EpicGamesLauncher.exe");
        await kit.ScanAsync();
        kit.Processes.Add(FortniteExe);
        await kit.ScanAsync();

        Assert.Equal(AgentEventType.FirstGameStarted, Assert.Single(await kit.GameEventsAsync()).Type);
    }

    [Fact]
    [Trait("Req", "AG-09")]
    public async Task GameInOtherSessionOrOutsideSessionState_Ignored()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.Ready, ProcessSamples.Fortnite);
        kit.Processes.Add(FortniteExe, sessionId: 1);
        await kit.ScanAsync();
        Assert.Empty(await kit.GameEventsAsync());

        await using var other = new ProcessKit();
        await other.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        other.Processes.Add(FortniteExe, sessionId: 0);
        await other.ScanAsync();
        Assert.Empty(await other.GameEventsAsync());
        Assert.Empty(other.View.Current.Processes);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Offline_EventsStayInJournalWithOccurredAt()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        kit.Unit.Link.IsOnline = false;
        kit.Unit.Time.Advance(TimeSpan.FromMinutes(10));
        kit.Processes.Add(FortniteExe);
        await kit.ScanAsync();

        var pending = await kit.Unit.Journal.GetPendingEventsAsync(0, 100, TestContext.Current.CancellationToken);
        var first = Assert.Single(pending, e => e.Type == AgentEventType.FirstGameStarted);
        Assert.Equal(AgentUnit.T0.AddMinutes(10), first.OccurredAt);
    }

    [Fact]
    [Trait("Req", "AG-11")]
    [Trait("Req", "NF-03")]
    public async Task NameMatchers_NeverOpenProcesses_PathMatcherOpensOncePerProcess()
    {
        await using var kit = new ProcessKit();
        await kit.InitializeAsync(StationState.SessionOpen, ProcessSamples.Fortnite);
        kit.Processes.Add(FortniteExe);
        kit.Processes.Add("notepad.exe");
        await kit.ScanAsync();
        await kit.ScanAsync();
        Assert.Empty(kit.Processes.PathQueries);

        await using var paths = new ProcessKit();
        var lol = CatalogSamples.Item("League of Legends", launchCommand: @"D:\Games\LoL\lol.exe", matchers: [@"D:\Games\LoL\"]);
        await paths.InitializeAsync(StationState.SessionOpen, lol);
        paths.Processes.Add("League of Legends.exe", path: @"D:\Games\LoL\Game\League of Legends.exe");
        paths.Processes.Add("notepad.exe", path: @"C:\Windows\notepad.exe");
        await paths.ScanAsync();
        await paths.ScanAsync();
        await paths.ScanAsync();
        Assert.Equal(2, paths.Processes.PathQueries.Count);
        Assert.Equal(AgentEventType.FirstGameStarted, Assert.Single(await paths.GameEventsAsync()).Type);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    public async Task ShellProcess_NeverMatchedEvenUnderGameFolder()
    {
        await using var kit = new ProcessKit();
        var games = CatalogSamples.Item("Tutto D:", launchCommand: @"D:\Games\x.exe", matchers: [@"D:\"]);
        await kit.InitializeAsync(StationState.SessionOpen, games);
        var shell = kit.Processes.Add("Underdome.Shell.exe", path: @"D:\Underdome\Underdome.Shell.exe");
        kit.Shell.Set(shell);
        await kit.ScanAsync();

        Assert.Empty(await kit.GameEventsAsync());
    }
}
