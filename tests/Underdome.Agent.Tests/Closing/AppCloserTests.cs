using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Agent.Closing;
using Underdome.Agent.Commands;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Closing;

// Req: AG-10, AG-11, AG-03 - piano 045, criteri 2, 3 e 9: prima WM_CLOSE tramite la shell, poi l'attesa configurata, poi la
// terminazione dei soli processi rimasti; closeItem risponde subito, CloseApp all'esito finale.
public sealed class AppCloserTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    [Fact]
    [Trait("Req", "AG-10")]
    public async Task ExitsAfterWmClose_NoTermination_Succeeded()
    {
        await using var kit = await StartAsync();
        var game = kit.Processes.Add("RocketLeague.exe");
        kit.ShellClosesWindows(exits: true);

        var result = await kit.DriveAsync(kit.Closer.CloseAllAsync(TestContext.Current.CancellationToken));

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Targeted);
        Assert.Equal([game], Assert.Single(kit.Shell.CloseRequests).ProcessIds);
        Assert.Empty(kit.Terminator.Calls);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    [Trait("Req", "AG-11")]
    public async Task DoesNotExit_TerminatedAfterGraceSeconds_Succeeded()
    {
        await using var kit = await StartAsync();
        var game = kit.Processes.Add("RocketLeague.exe");
        kit.ShellClosesWindows(exits: false);

        var result = await kit.DriveAsync(kit.Closer.CloseAllAsync(TestContext.Current.CancellationToken));

        Assert.True(result.Succeeded);
        var (pid, at) = Assert.Single(kit.Terminator.Calls);
        Assert.Equal(game, pid);
        Assert.InRange(at, T0.AddSeconds(10), T0.AddSeconds(11));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public async Task DoesNotExit_TerminationDenied_RemainingCountedAndWarning()
    {
        await using var kit = await StartAsync();
        kit.Processes.Add("RocketLeague.exe");
        kit.ShellClosesWindows(exits: false);
        kit.Terminator.Behavior = _ => ProcessTerminateOutcome.AccessDenied;

        var result = await kit.DriveAsync(kit.Closer.CloseAllAsync(TestContext.Current.CancellationToken));

        Assert.False(result.Succeeded);
        Assert.Equal(1, result.Remaining);
        Assert.Contains(kit.Logger.Collector.GetSnapshot(), r => r.Id.Id == 1955 && r.Level == LogLevel.Warning);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public async Task ShellDisconnected_NoCloseWindows_TerminatedAfterGrace()
    {
        await using var kit = await StartAsync();
        var game = kit.Processes.Add("RocketLeague.exe");
        kit.Shell.IsShellConnected = false;

        var result = await kit.DriveAsync(kit.Closer.CloseAllAsync(TestContext.Current.CancellationToken));

        Assert.True(result.Succeeded);
        Assert.Empty(kit.Shell.Sent);
        var (pid, at) = Assert.Single(kit.Terminator.Calls);
        Assert.Equal(game, pid);
        Assert.InRange(at, T0.AddSeconds(10), T0.AddSeconds(11));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public async Task ShellDoesNotAnswer_WaitsAckTimeoutThenGrace()
    {
        await using var kit = await StartAsync();
        kit.Processes.Add("RocketLeague.exe");
        kit.Shell.IsShellConnected = true;

        await kit.DriveAsync(kit.Closer.CloseAllAsync(TestContext.Current.CancellationToken));

        Assert.Single(kit.Shell.CloseRequests);
        Assert.InRange(Assert.Single(kit.Terminator.Calls).At, T0.AddSeconds(12), T0.AddSeconds(13));
        Assert.Contains(kit.Logger.Collector.GetSnapshot(), r => r.Id.Id == 1953);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    [Trait("Req", "NF-09")]
    public async Task GraceSeconds_FromConfiguration()
    {
        await using var kit = await StartAsync();
        kit.Unit.OptionsValue.Value.Close.GraceSeconds = 3;
        var closer = new AppCloser(
            kit.Unit.State, kit.Process.Catalog.Store, kit.Process.Sessions, kit.Processes, new ClosableProcessSelector(kit.Options), kit.Launched,
            kit.Process.Shell, kit.Shell, kit.Terminator, kit.Background, kit.Unit.Time, kit.Options, NullLogger<AppCloser>.Instance);
        using var _ = closer;
        kit.Processes.Add("RocketLeague.exe");
        kit.Shell.IsShellConnected = false;

        await kit.DriveAsync(closer.CloseAllAsync(TestContext.Current.CancellationToken));

        Assert.InRange(Assert.Single(kit.Terminator.Calls).At, T0.AddSeconds(3), T0.AddSeconds(4));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public async Task CloseItem_InGame_AcceptedImmediately_ThenClosedInBackground()
    {
        await using var kit = await StartAsync(StationState.InGame);
        var game = kit.Processes.Add("RocketLeague.exe");
        var other = kit.Processes.Add("Discord.exe");
        kit.Shell.IsShellConnected = true;

        var result = await kit.Closer.CloseItemAsync(ProcessSamples.RocketLeague.Id, TestContext.Current.CancellationToken);

        // Risposta prima di qualunque attesa: l'orologio finto non e' ancora avanzato.
        Assert.Equal(ShellRequestOutcome.Accepted, result.Outcome);
        Assert.Empty(kit.Terminator.Calls);
        await kit.DriveAsync(kit.Background.WhenIdleAsync());
        Assert.Equal([game], Assert.Single(kit.Shell.CloseRequests).ProcessIds);
        Assert.Equal(game, Assert.Single(kit.Terminator.Calls).ProcessId);
        Assert.Contains(other, kit.Processes.Capture().Select(p => p.ProcessId));
    }

    [Theory]
    [Trait("Req", "AG-10")]
    [InlineData(StationState.Ready, true, ShellProtocol.ErrorCodes.NotAllowedInState)]
    [InlineData(StationState.Cleaning, true, ShellProtocol.ErrorCodes.NotAllowedInState)]
    [InlineData(StationState.SessionOpen, false, ShellProtocol.ErrorCodes.UnknownItem)]
    public async Task CloseItem_WrongStateOrUnknownItem_Rejected(StationState state, bool known, string expected)
    {
        await using var kit = await StartAsync(state);
        kit.Processes.Add("RocketLeague.exe");

        var result = await kit.Closer.CloseItemAsync(known ? ProcessSamples.RocketLeague.Id : Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal(ShellRequestOutcome.Rejected, result.Outcome);
        Assert.Equal(expected, result.ErrorCode);
        await kit.Background.WhenIdleAsync();
        Assert.Empty(kit.Shell.Sent);
        Assert.Empty(kit.Terminator.Calls);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    [Trait("Req", "AG-03")]
    public async Task CloseAppCommand_ProcessDoesNotExit_SucceededAfterClosure()
    {
        await using var kit = await StartAsync(StationState.InGame);
        var game = kit.Processes.Add("RocketLeague.exe");
        kit.ShellClosesWindows(exits: false);
        using var processor = Processor(kit);

        var execution = await kit.DriveAsync(processor.ProcessAsync(
            CommandKit.Command(CommandType.CloseApp, new CloseAppPayload(ProcessSamples.RocketLeague.Id)), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Succeeded, execution.Result.Outcome);
        Assert.Equal(game, Assert.Single(kit.Terminator.Calls).ProcessId);
        Assert.InRange(kit.Unit.Time.GetUtcNow(), T0.AddSeconds(10), T0.AddSeconds(20));
    }

    [Fact]
    [Trait("Req", "AG-10")]
    [Trait("Req", "AG-03")]
    public async Task CloseAppCommand_TerminationDenied_FailedCloseFailed()
    {
        await using var kit = await StartAsync(StationState.Maintenance);
        kit.Processes.Add("RocketLeague.exe");
        kit.Shell.IsShellConnected = false;
        kit.Terminator.Behavior = _ => ProcessTerminateOutcome.AccessDenied;
        using var processor = Processor(kit);

        var execution = await kit.DriveAsync(processor.ProcessAsync(
            CommandKit.Command(CommandType.CloseApp, new CloseAppPayload(ProcessSamples.RocketLeague.Id)), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Failed, execution.Result.Outcome);
        Assert.Equal("close-failed", execution.Result.ErrorCode);
    }

    [Theory]
    [Trait("Req", "AG-03")]
    [InlineData(StationState.Ready, true, "not-allowed-in-state")]
    [InlineData(StationState.InGame, false, "unknown-item")]
    public async Task CloseAppCommand_WrongStateOrUnknownItem_Rejected(StationState state, bool known, string expected)
    {
        await using var kit = await StartAsync(state);
        kit.Processes.Add("RocketLeague.exe");
        using var processor = Processor(kit);

        var execution = await processor.ProcessAsync(
            CommandKit.Command(CommandType.CloseApp, new CloseAppPayload(known ? ProcessSamples.RocketLeague.Id : Guid.NewGuid())), TestContext.Current.CancellationToken);

        Assert.Equal(CommandOutcome.Rejected, execution.Result.Outcome);
        Assert.Equal(expected, execution.Result.ErrorCode);
        Assert.Empty(kit.Terminator.Calls);
    }

    internal static async Task<CloseKit> StartAsync(StationState state = StationState.InGame)
    {
        var kit = new CloseKit();
        await kit.Process.InitializeAsync(state, ProcessSamples.RocketLeague, ProcessSamples.Discord);
        return kit;
    }

    private static CommandProcessor Processor(CloseKit kit) => new(
        kit.Unit.Journal,
        kit.Unit.Clock,
        [new CloseAppCommandHandler(kit.Unit.State, kit.Process.Catalog.Store, kit.Closer, NullLogger<CloseAppCommandHandler>.Instance)],
        NullLogger<CommandProcessor>.Instance);
}
