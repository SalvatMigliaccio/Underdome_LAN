using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Cleanup;
using Underdome.Agent.Closing;
using Underdome.Agent.Session;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Closing;

// Req: AG-05, SC-10, AG-10 - piano 045, criterio 4: fine sessione e passo di pulizia chiudono tutto; un processo che non si
// chiude fa fallire la pulizia (Bloccata).
public sealed class CloseOnSessionEndAndCleanupTests
{
    [Fact]
    [Trait("Req", "AG-05")]
    [Trait("Req", "AG-10")]
    public async Task ClientEndsSessionWithGameOpen_GameClosed()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.InGame);
        var game = kit.Processes.Add("RocketLeague.exe");
        var steam = kit.Processes.Add("steam.exe");
        var notepad = kit.Processes.Add("notepad.exe");
        kit.ShellClosesWindows(exits: true);
        using var actions = new ClientActions(
            kit.Unit.State, kit.Unit.Journal, kit.Unit.Link, kit.Unit.Clock, kit.Unit.Alerts, kit.Closer, kit.Background, kit.Unit.Time,
            kit.Options, NullLogger<ClientActions>.Instance);

        var result = await actions.EndSessionAsync(TestContext.Current.CancellationToken);
        await kit.DriveAsync(kit.Background.WhenIdleAsync());

        Assert.Equal(ShellRequestOutcome.Accepted, result.Outcome);
        var remaining = kit.Processes.Capture().Select(p => p.ProcessId).ToList();
        Assert.DoesNotContain(game, remaining);
        Assert.DoesNotContain(steam, remaining);
        Assert.Contains(notepad, remaining);
        Assert.Equal(StationState.Closing, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "AG-05")]
    [Trait("Req", "SC-10")]
    public async Task CleanupWithResistingProcess_CleanupFailedAppsStillRunning_Blocked()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Cleaning);
        kit.Processes.Add("RocketLeague.exe");
        kit.Shell.IsShellConnected = false;
        kit.Terminator.Behavior = _ => ProcessTerminateOutcome.AccessDenied;
        using var runner = Runner(kit, acknowledged: true);

        var ready = await kit.DriveAsync(runner.RunAsync(TestContext.Current.CancellationToken));

        Assert.False(ready);
        Assert.Equal(StationState.Blocked, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        var failed = Assert.Single(await kit.Unit.EventsAsync(), e => e.Type == AgentEventType.CleanupFailed);
        Assert.Equal("apps-still-running", ((CleanupFailedPayload)failed.Payload!).ErrorCode);
    }

    [Fact]
    [Trait("Req", "AG-05")]
    [Trait("Req", "CV-02")]
    public async Task CleanupClosesEverything_WithConsent_Ready()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Cleaning);
        var game = kit.Processes.Add("RocketLeague.exe");
        kit.Shell.IsShellConnected = false;
        using var runner = Runner(kit, acknowledged: true);

        var ready = await kit.DriveAsync(runner.RunAsync(TestContext.Current.CancellationToken));

        Assert.True(ready);
        Assert.Equal(game, Assert.Single(kit.Terminator.Calls).ProcessId);
        Assert.Equal(StationState.Ready, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    private static CleanupRunner Runner(CloseKit kit, bool acknowledged)
    {
        var options = AgentUnit.Options(o =>
        {
            o.Cleanup.Steps.Add(CleanupStepNames.CloseClientApplications);
            o.Cleanup.PartialCleanupAcknowledged = acknowledged;
        });
        return new CleanupRunner(
            kit.Unit.Journal, kit.Unit.State, kit.Unit.Clock, kit.Unit.Alerts, kit.Unit.Time, [new CloseClientApplicationsStep(kit.Closer)], options,
            NullLogger<CleanupRunner>.Instance);
    }
}
