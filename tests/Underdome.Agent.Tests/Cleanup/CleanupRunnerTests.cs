using Underdome.Agent.Cleanup;
using Underdome.Agent.Storage;
using Underdome.Agent.Tests.Support;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Tests.Cleanup;

// Req: SC-10, CV-02 - piano 038, criteri 7 e 8 (Q69).
public sealed class CleanupRunnerTests
{
    private static readonly DateTimeOffset T0 = AgentUnit.T0;

    private static async Task<AgentUnit.Kit> StartAsync(bool acknowledged, params ICleanupStep[] steps)
    {
        var kit = new AgentUnit.Kit(
            T0,
            o =>
            {
                o.Cleanup.PartialCleanupAcknowledged = acknowledged;
                foreach (var step in steps)
                {
                    o.Cleanup.Steps.Add(step.Name);
                }
            },
            steps);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(
            LocalStationState.Initial(T0) with { State = StationState.Cleaning, OpenSessionId = Guid.NewGuid(), AccessRequestStatus = LocalAccessRequestStatus.Accepted },
            TestContext.Current.CancellationToken);
        return kit;
    }

    private static string? FailureCode(IReadOnlyList<AgentEvent> events) =>
        events.Where(e => e.Type == AgentEventType.CleanupFailed).Select(e => ((CleanupFailedPayload)e.Payload!).ErrorCode).SingleOrDefault();

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_NoStepsNoConsent_CleanupIncompleteBlockedAlert()
    {
        await using var kit = await StartAsync(acknowledged: false);

        var ready = await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken);

        Assert.False(ready);
        var events = await kit.EventsAsync();
        Assert.Equal(AgentEventType.CleanupStarted, events[0].Type);
        Assert.Equal("cleanup-incomplete", FailureCode(events));
        Assert.DoesNotContain(events, e => e.Type == AgentEventType.CleanupSucceeded);
        var state = await kit.State.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.Blocked, state.State);
        Assert.False(state.CleanupPending);
        var alert = kit.Alerts.Peek()!;
        Assert.Equal(AgentAlertType.CleanupFailed, alert.Type);
        Assert.Equal("cleanup-incomplete", alert.Code);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_WithConsentAndStepsSucceeded_ReadyAndSessionCleared()
    {
        var step = new FakeCleanupStep("ok-step", _ => Task.FromResult(CleanupStepResult.Success));
        await using var kit = await StartAsync(acknowledged: true, step);

        var ready = await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken);

        Assert.True(ready);
        Assert.Equal([AgentEventType.CleanupStarted, AgentEventType.CleanupSucceeded], (await kit.EventsAsync()).Select(e => e.Type));
        var state = await kit.State.GetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.Ready, state.State);
        Assert.Null(state.OpenSessionId);
        Assert.Equal(LocalAccessRequestStatus.None, state.AccessRequestStatus);
        Assert.False(state.CleanupPending);
        Assert.Equal(0, kit.Alerts.Count);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_StepFails_BlockedWithStepCode()
    {
        var step = new FakeCleanupStep("bad-step", _ => Task.FromResult(CleanupStepResult.Failure("x-failed")));
        await using var kit = await StartAsync(acknowledged: true, step);

        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal("x-failed", FailureCode(await kit.EventsAsync()));
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_StepOverTimeout_BlockedStepTimeout()
    {
        var step = new FakeCleanupStep("slow-step", async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return CleanupStepResult.Success;
        });
        await using var kit = await StartAsync(acknowledged: true, step);

        var run = kit.Cleanup.RunAsync(TestContext.Current.CancellationToken);
        await Underdome.Server.Tests.Support.TimerTimeProvider.WaitUntilAsync(() => kit.Time.PendingTimers > 0, "timer del passo");
        kit.Time.Advance(TimeSpan.FromSeconds(61));

        Assert.False(await run);
        Assert.Equal("step-timeout", FailureCode(await kit.EventsAsync()));
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_NotInCleaning_NoEventsNoStateChange()
    {
        await using var kit = new AgentUnit.Kit(T0, o => o.Cleanup.PartialCleanupAcknowledged = true);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Blocked }, TestContext.Current.CancellationToken);

        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        Assert.Empty(await kit.EventsAsync());
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Boot_CleanupPendingAfterCrash_RestartedNoSessionAndCleanupRepeated()
    {
        await using var kit = await StartAsync(acknowledged: true);
        await kit.Journal.SaveStateAsync(
            LocalStationState.Initial(T0) with { State = StationState.Cleaning, OpenSessionId = Guid.NewGuid(), CleanupPending = true },
            TestContext.Current.CancellationToken);

        // Server non raggiungibile: decide il journal; la sessione e' gia' chiusa (pulizia a meta').
        await kit.Boot().RunAsync(TestContext.Current.CancellationToken);

        var events = await kit.EventsAsync();
        Assert.Equal(new StateChangedPayload(AgentStateTrigger.AgentRestarted), events[0].Payload);
        Assert.Contains(events, e => e.Payload is StateChangedPayload { Trigger: AgentStateTrigger.BootCompletedNoSession });
        Assert.Contains(events, e => e.Type == AgentEventType.CleanupStarted);
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }
}
