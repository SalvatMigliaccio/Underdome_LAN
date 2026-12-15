using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Agent.Commands;
using Underdome.Agent.Configuration;
using Underdome.Agent.Power;
using Underdome.Agent.Tests.Closing;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Power;

// Req: WL-05, D-26, AG-03, NF-09 - piano 045, criteri 5, 6 e 7: spegnimento e riavvio solo da Pronta, Manutenzione e Bloccata,
// chiusura ordinata prima, CleanShutdown solo per lo spegnimento, ripristino dopo un errore, mai reale in CurrentUser.
public sealed class PowerCommandHandlerTests
{
    private const uint ForceOthers = 0x1;
    private const uint Restart = 0x4;
    private const uint PowerOff = 0x8;
    private const uint PlannedOther = 0x8000_0000;

    [Theory]
    [Trait("Req", "WL-05")]
    [InlineData(CommandType.Shutdown, StationState.InGame)]
    [InlineData(CommandType.Shutdown, StationState.SessionOpen)]
    [InlineData(CommandType.Restart, StationState.Cleaning)]
    [InlineData(CommandType.Shutdown, StationState.Off)]
    public async Task NotAllowedState_Rejected_NothingDone(CommandType type, StationState state)
    {
        await using var kit = await AppCloserTests.StartAsync(state);
        var power = new FakePowerApi();
        using var processor = Processor(kit, power, AgentSessionMode.Wts, out _);

        var execution = await processor.ProcessAsync(CommandKit.Command(type), TestContext.Current.CancellationToken);

        Assert.Equal(CommandOutcome.Rejected, execution.Result.Outcome);
        Assert.Equal("not-allowed-in-state", execution.Result.ErrorCode);
        Assert.Equal(0, power.PrivilegeCalls);
        Assert.Empty(power.Shutdowns);
        Assert.False((await kit.Unit.Journal.GetBootInfoAsync(TestContext.Current.CancellationToken)).CleanShutdown);
    }

    [Fact]
    [Trait("Req", "WL-05")]
    [Trait("Req", "D-26")]
    public async Task ShutdownFromReady_AppsClosedThenOffCleanShutdownPowerOff_Succeeded()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Ready);
        var steam = kit.Processes.Add("steam.exe");
        kit.Shell.IsShellConnected = false;
        var power = new FakePowerApi();
        using var processor = Processor(kit, power, AgentSessionMode.Wts, out _);

        var execution = await kit.DriveAsync(processor.ProcessAsync(CommandKit.Command(CommandType.Shutdown), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Succeeded, execution.Result.Outcome);
        Assert.Equal(steam, Assert.Single(kit.Terminator.Calls).ProcessId);
        Assert.Equal(StationState.Off, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.True((await kit.Unit.Journal.GetBootInfoAsync(TestContext.Current.CancellationToken)).CleanShutdown);
        Assert.Equal(1, power.PrivilegeCalls);
        Assert.Equal((5u, PowerOff | ForceOthers, PlannedOther), Assert.Single(power.Shutdowns));
    }

    [Fact]
    [Trait("Req", "WL-05")]
    [Trait("Req", "D-26")]
    public async Task RestartFromBlocked_RestartFlag_NoCleanShutdown_StateUnchanged()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Blocked);
        var power = new FakePowerApi();
        using var processor = Processor(kit, power, AgentSessionMode.Wts, out _);

        var execution = await kit.DriveAsync(processor.ProcessAsync(CommandKit.Command(CommandType.Restart), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Succeeded, execution.Result.Outcome);
        Assert.Equal((5u, Restart | ForceOthers, PlannedOther), Assert.Single(power.Shutdowns));
        Assert.False((await kit.Unit.Journal.GetBootInfoAsync(TestContext.Current.CancellationToken)).CleanShutdown);
        Assert.Equal(StationState.Blocked, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "WL-05")]
    public async Task ShutdownFromMaintenance_Allowed()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Maintenance);
        var power = new FakePowerApi();
        using var processor = Processor(kit, power, AgentSessionMode.Wts, out _);

        var execution = await kit.DriveAsync(processor.ProcessAsync(CommandKit.Command(CommandType.Shutdown), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Succeeded, execution.Result.Outcome);
        Assert.Equal(StationState.Off, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Theory]
    [Trait("Req", "WL-05")]
    [InlineData(0, 5)]
    [InlineData(1300, 0)]
    public async Task ShutdownApiError_FailedShutdownFailed_StateAndFlagRestored(int privilegeError, int shutdownError)
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Ready);
        var power = new FakePowerApi { PrivilegeError = privilegeError, ShutdownError = shutdownError };
        using var processor = Processor(kit, power, AgentSessionMode.Wts, out var logger);

        var execution = await kit.DriveAsync(processor.ProcessAsync(CommandKit.Command(CommandType.Shutdown), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Failed, execution.Result.Outcome);
        Assert.Equal("shutdown-failed", execution.Result.ErrorCode);
        Assert.False((await kit.Unit.Journal.GetBootInfoAsync(TestContext.Current.CancellationToken)).CleanShutdown);
        Assert.Equal(StationState.Ready, (await kit.Unit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.Contains(logger.Collector.GetSnapshot(), r => r.Id.Id == 1963 && r.Level == LogLevel.Error);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "WL-05")]
    [InlineData(CommandType.Shutdown)]
    [InlineData(CommandType.Restart)]
    public async Task CurrentUser_AlwaysSimulated_NoPowerApiCall_WarningSucceeded(CommandType type)
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Ready);
        var power = new FakePowerApi();
        using var processor = Processor(kit, power, AgentSessionMode.CurrentUser, out var logger);

        var execution = await kit.DriveAsync(processor.ProcessAsync(CommandKit.Command(type), TestContext.Current.CancellationToken));

        Assert.Equal(CommandOutcome.Succeeded, execution.Result.Outcome);
        Assert.Equal(0, power.PrivilegeCalls);
        Assert.Empty(power.Shutdowns);
        Assert.Contains(logger.Collector.GetSnapshot(), r => r.Id.Id == 1961 && r.Level == LogLevel.Warning);
        Assert.Equal(type == CommandType.Shutdown, (await kit.Unit.Journal.GetBootInfoAsync(TestContext.Current.CancellationToken)).CleanShutdown);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task DelaySeconds_FromConfiguration()
    {
        await using var kit = await AppCloserTests.StartAsync(StationState.Ready);
        var power = new FakePowerApi();
        var options = AgentUnit.Options(o =>
        {
            o.SessionMode = AgentSessionMode.Wts;
            o.Shutdown.DelaySeconds = 30;
        });
        var handler = new PowerCommandHandler(kit.Unit.State, kit.Unit.Journal, kit.Closer, power, options, NullLogger<PowerCommandHandler>.Instance);
        using var processor = new CommandProcessor(kit.Unit.Journal, kit.Unit.Clock, [handler], NullLogger<CommandProcessor>.Instance);

        await kit.DriveAsync(processor.ProcessAsync(CommandKit.Command(CommandType.Shutdown), TestContext.Current.CancellationToken));

        Assert.Equal(30u, Assert.Single(power.Shutdowns).Delay);
    }

    private static CommandProcessor Processor(CloseKit kit, FakePowerApi power, AgentSessionMode mode, out FakeLogger<PowerCommandHandler> logger)
    {
        logger = new FakeLogger<PowerCommandHandler>();
        var options = AgentUnit.Options(o => o.SessionMode = mode);
        var handler = new PowerCommandHandler(kit.Unit.State, kit.Unit.Journal, kit.Closer, power, options, logger);
        return new CommandProcessor(kit.Unit.Journal, kit.Unit.Clock, [handler], NullLogger<CommandProcessor>.Instance);
    }
}
