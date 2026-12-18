using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Commands;

// Req: D-22, SC-10, AG-03, CV-01 - piano 052, par. 5.4, criterio 8: "Riprova pulizia" con stato locale Pronta.
public sealed class RetryCleanupRealignTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    private static async Task<(AgentUnit.Kit Kit, CommandKit Commands)> StartAsync(LocalStationState state, bool acknowledged, IJournalFaultInjector? faults = null)
    {
        var kit = new AgentUnit.Kit(T0, o => o.Cleanup.PartialCleanupAcknowledged = acknowledged, faults: faults);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(state, TestContext.Current.CancellationToken);
        return (kit, new CommandKit(kit));
    }

    [Theory]
    [Trait("Req", "D-22")]
    [Trait("Req", "AG-03")]
    [InlineData(StationState.Ready)]
    [InlineData(StationState.AccessRequested)]
    public async Task FromReadyOrAccessRequested_AlignsToCleaning_ThenRealCleanup(StationState state)
    {
        var ct = TestContext.Current.CancellationToken;
        var (kit, commands) = await StartAsync(
            LocalStationState.Initial(T0) with { State = state, AccessRequestStatus = state == StationState.AccessRequested ? LocalAccessRequestStatus.Pending : LocalAccessRequestStatus.None },
            acknowledged: true);
        await using var _ = kit;
        await using var __ = commands;
        var command = CommandKit.Command(CommandType.RetryCleanup);

        // Prima della risposta: Pulizia ed esito salvati insieme, pulizia non ancora partita.
        var execution = await commands.Processor.ProcessAsync(command, ct);
        Assert.Equal(CommandOutcome.Succeeded, execution.Result.Outcome);
        var aligned = await kit.State.GetAsync(ct);
        Assert.Equal(StationState.Cleaning, aligned.State);
        Assert.Equal(LocalAccessRequestStatus.None, aligned.AccessRequestStatus);
        Assert.Equal(CommandOutcome.Succeeded, (await kit.Journal.TryGetCommandOutcomeAsync(command.CommandId, ct))!.Outcome);
        Assert.True(CommandKit.HasWarning(commands.StationLogger, 1609));
        Assert.DoesNotContain(await kit.EventsAsync(), e => e.Type == AgentEventType.CleanupStarted);

        // Dopo la risposta: pulizia vera con i suoi eventi.
        execution.AfterReply!.Invoke();
        await commands.Background.WhenIdleAsync();
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(ct)).State);
        Assert.Equal([AgentEventType.CleanupStarted, AgentEventType.CleanupSucceeded], (await kit.EventsAsync()).Select(e => e.Type));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    public async Task FromReady_WithoutPartialConsent_EndsBlocked()
    {
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, acknowledged: false);
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup));

        Assert.Equal(CommandOutcome.Succeeded, result.Outcome);
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.Equal([AgentEventType.CleanupStarted, AgentEventType.CleanupFailed], (await kit.EventsAsync()).Select(e => e.Type));
    }

    private static LocalStationState NotAllowedState(string label) => label switch
    {
        "ready-cleanup-pending" => LocalStationState.Initial(T0) with { State = StationState.Ready, CleanupPending = true },
        "ready-open-session" => LocalStationState.Initial(T0) with { State = StationState.Ready, OpenSessionId = Guid.NewGuid() },
        "session-open" => LocalStationState.Initial(T0) with { State = StationState.SessionOpen, OpenSessionId = Guid.NewGuid() },
        "in-game" => LocalStationState.Initial(T0) with { State = StationState.InGame, OpenSessionId = Guid.NewGuid(), TimeStartedAt = T0 },
        "closing" => LocalStationState.Initial(T0) with { State = StationState.Closing, OpenSessionId = Guid.NewGuid() },
        "cleaning" => LocalStationState.Initial(T0) with { State = StationState.Cleaning, CleanupPending = true },
        "maintenance" => LocalStationState.Initial(T0) with { State = StationState.Maintenance },
        _ => throw new ArgumentOutOfRangeException(nameof(label)),
    };

    [Theory]
    [Trait("Req", "D-22")]
    [Trait("Req", "AG-03")]
    [InlineData("ready-cleanup-pending")]
    [InlineData("ready-open-session")]
    [InlineData("session-open")]
    [InlineData("in-game")]
    [InlineData("closing")]
    [InlineData("cleaning")]
    [InlineData("maintenance")]
    public async Task OtherStates_RejectedNotAllowedInState(string label)
    {
        var state = NotAllowedState(label);
        var (kit, commands) = await StartAsync(state, acknowledged: true);
        await using var _ = kit;
        await using var __ = commands;

        var result = await commands.RunAsync(CommandKit.Command(CommandType.RetryCleanup));

        Assert.Equal(CommandOutcome.Rejected, result.Outcome);
        Assert.Equal("not-allowed-in-state", result.ErrorCode);
        Assert.Equal(state.State, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.False(CommandKit.HasWarning(commands.StationLogger, 1609));
        Assert.Empty(await kit.EventsAsync());
    }

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "AG-03")]
    public async Task FromReady_FaultBeforeCommit_NeitherStateNorSucceededSaved()
    {
        var ct = TestContext.Current.CancellationToken;
        var faults = new ThrowingFaultInjector(nameof(AgentJournal.SaveStateAsync)) { Armed = false };
        var (kit, commands) = await StartAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, acknowledged: true, faults);
        await using var _ = kit;
        await using var __ = commands;
        faults.Armed = true;
        var command = CommandKit.Command(CommandType.RetryCleanup);

        var execution = await commands.Processor.ProcessAsync(command, ct);
        faults.Armed = false;

        Assert.Equal(CommandOutcome.Failed, execution.Result.Outcome);
        Assert.Null(execution.AfterReply);
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(ct)).State);
        Assert.Equal(CommandOutcome.Failed, (await kit.Journal.TryGetCommandOutcomeAsync(command.CommandId, ct))!.Outcome);
        Assert.Empty(await kit.EventsAsync());
    }
}
