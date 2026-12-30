using Underdome.Agent.Connection;
using Underdome.Agent.Lifecycle;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Lifecycle;

// Req: D-26, TR-06, CV-02, D-21 - piano 037, criteri 5 e 6.
public sealed class BootSequenceTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    [Fact]
    [Trait("Req", "D-26")]
    public async Task Boot_AfterCleanShutdown_SendsAgentStarted()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, ct);
        await kit.Journal.MarkCleanShutdownAsync(ct);

        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(AgentStateTrigger.AgentStarted, Trigger(events[0]));
        Assert.False((await kit.Journal.GetBootInfoAsync(ct)).CleanShutdown);
        Assert.True(kit.BootState.IsCompleted);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    [Trait("Req", "D-26")]
    public async Task Boot_InGameAfterTenMinutesSilence_RestartedGapAndInGame()
    {
        var sessionId = Guid.NewGuid();
        await using var kit = new AgentUnit.Kit(T0.AddMinutes(10));
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(
            LocalStationState.Initial(T0) with { State = StationState.InGame, OpenSessionId = sessionId, SessionOpenedAt = T0.AddHours(-1), TimeStartedAt = T0.AddMinutes(-50) },
            ct);
        await kit.Journal.TouchAliveAsync(T0, ct);

        // Server non raggiungibile: decide il journal.
        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(AgentStateTrigger.AgentRestarted, Trigger(events[0]));
        var gap = Assert.IsType<GapPayload>(Assert.Single(events, e => e.Type == AgentEventType.GapDetected).Payload);
        Assert.Equal(sessionId, gap.SessionId);
        Assert.Equal(T0, gap.From);
        Assert.Equal(T0.AddMinutes(10), gap.To);
        Assert.Equal(AgentStateTrigger.BootCompletedInGame, Trigger(events[^1]));
        Assert.Equal(StationState.InGame, (await kit.State.GetAsync(ct)).State);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    public async Task Boot_InGameAfterTwentySeconds_NoGap()
    {
        await using var kit = new AgentUnit.Kit(T0.AddSeconds(20));
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(
            LocalStationState.Initial(T0) with { State = StationState.InGame, OpenSessionId = Guid.NewGuid(), TimeStartedAt = T0.AddMinutes(-5) },
            ct);
        await kit.Journal.TouchAliveAsync(T0, ct);

        await kit.Boot().RunAsync(ct);

        Assert.DoesNotContain(await kit.EventsAsync(), e => e.Type == AgentEventType.GapDetected);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "D-26")]
    public async Task Boot_ReadyWithoutSession_CleaningThenIncompleteCleanupFailsNeverReady()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, ct);
        var states = new List<StationState>();
        kit.State.StateChanged += (_, e) => states.Add(e.Current.State);

        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(AgentStateTrigger.AgentRestarted, Trigger(events[0]));
        Assert.Contains(events, e => Trigger(e) == AgentStateTrigger.BootCompletedNoSession);
        Assert.Contains(events, e => e.Type == AgentEventType.CleanupStarted);
        var failed = Assert.Single(events, e => e.Type == AgentEventType.CleanupFailed);
        Assert.Equal("cleanup-incomplete", Assert.IsType<CleanupFailedPayload>(failed.Payload).ErrorCode);

        var final = await kit.State.GetAsync(ct);
        Assert.Equal(StationState.Blocked, final.State);
        Assert.False(final.CleanupPending);
        Assert.Contains(StationState.Cleaning, states);
        Assert.DoesNotContain(StationState.Ready, states);

        // Piano 071, Q119 = A: l'avviso lo crea il server dall'evento CleanupFailed, l'agente non manda ReportAlert.
        Assert.Equal(0, kit.Alerts.Count);
    }

    [Fact]
    [Trait("Req", "D-21")]
    [Trait("Req", "D-26")]
    public async Task Boot_PendingEnterMaintenanceWithoutSession_Maintenance()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        kit.Link.FirstHello = AgentUnit.Hello(T0, StationState.Booting, pending: [Maintenance()]);

        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(AgentStateTrigger.BootCompletedMaintenance, Trigger(events[^1]));
        var state = await kit.State.GetAsync(ct);
        Assert.Equal(StationState.Maintenance, state.State);
        Assert.True(state.MaintenanceRequested);
    }

    [Fact]
    [Trait("Req", "D-21")]
    [Trait("Req", "D-26")]
    public async Task Boot_PendingEnterMaintenanceWithOpenSession_SessionWins()
    {
        var sessionId = Guid.NewGuid();
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        kit.Link.FirstHello = AgentUnit.Hello(T0, StationState.Booting, AgentUnit.Session(sessionId, T0.AddMinutes(-5), null), [Maintenance()]);

        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(AgentStateTrigger.BootCompletedSessionOpen, Trigger(events[^1]));
        var state = await kit.State.GetAsync(ct);
        Assert.Equal(StationState.SessionOpen, state.State);
        Assert.Equal(sessionId, state.OpenSessionId);
    }

    [Fact]
    [Trait("Req", "D-26")]
    public async Task Boot_TriggerRejectedByServer_RetriesOnceWithOtherTrigger()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, ct);
        kit.Link.FirstHello = AgentUnit.Hello(T0, StationState.Off);
        kit.Delivery.Result = seq => seq == 1
            ? new EventDeliveryResult(EventDeliveryStatus.Rejected, EventRejectionReason.TransitionNotAllowed)
            : EventDeliveryResult.Accepted;

        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(AgentStateTrigger.AgentRestarted, Trigger(events[0]));
        Assert.Equal(AgentStateTrigger.AgentStarted, Trigger(events[1]));
        Assert.Equal(AgentStateTrigger.BootCompletedNoSession, Trigger(events[2]));
    }

    [Fact]
    [Trait("Req", "D-26")]
    public async Task Boot_BothTriggersRejected_AdoptsServerState()
    {
        await using var kit = new AgentUnit.Kit(T0);
        var ct = TestContext.Current.CancellationToken;
        await kit.Journal.InitializeAsync(ct);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Ready }, ct);
        kit.Link.FirstHello = AgentUnit.Hello(T0, StationState.Maintenance);
        kit.Link.LastHello = kit.Link.FirstHello;
        kit.Delivery.Result = _ => new EventDeliveryResult(EventDeliveryStatus.Rejected, EventRejectionReason.TransitionNotAllowed);

        await kit.Boot().RunAsync(ct);

        var events = await kit.EventsAsync();
        Assert.Equal(2, events.Count);
        Assert.Equal(StationState.Maintenance, (await kit.State.GetAsync(ct)).State);
        Assert.True(kit.BootState.IsCompleted);
    }

    private static CommandEnvelope Maintenance() =>
        new(Guid.NewGuid(), CommandType.EnterMaintenance, null, T0.AddMinutes(-1), T0.AddMinutes(9));

    private static AgentStateTrigger? Trigger(AgentEvent ev) => (ev.Payload as StateChangedPayload)?.Trigger;
}
