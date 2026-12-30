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
    public async Task Run_NoStepsNoConsent_CleanupIncompleteBlockedNoAgentAlert()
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

        // Piano 071, Q119 = A: l'avviso lo crea il server dall'evento (con il codice), nessun ReportAlert dall'agente.
        Assert.Equal(0, kit.Alerts.Count);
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

    // Piano 071, criteri 1, 8 e 9: regola di completezza, sviluppo (CurrentUser), ripetizione dopo un riavvio.

    private static (FakeCleanupStep[] Steps, List<string> Calls) RecordingSteps(IEnumerable<string> names)
    {
        var calls = new List<string>();
        var steps = names.Select(name => new FakeCleanupStep(name, _ =>
        {
            lock (calls)
            {
                calls.Add(name);
            }

            return Task.FromResult(CleanupStepResult.Success);
        })).ToArray();
        return (steps, calls);
    }

    private static async Task<AgentUnit.Kit> StartWtsAsync(bool acknowledged, ICleanupStep[] steps, bool pending = false)
    {
        var kit = new AgentUnit.Kit(
            T0,
            o =>
            {
                o.SessionMode = Underdome.Agent.Configuration.AgentSessionMode.Wts;
                o.ClientUserName = "Cliente";
                o.Cleanup.PartialCleanupAcknowledged = acknowledged;
                foreach (var step in steps)
                {
                    o.Cleanup.Steps.Add(step.Name);
                }
            },
            steps);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(
            LocalStationState.Initial(T0) with { State = StationState.Cleaning, OpenSessionId = Guid.NewGuid(), CleanupPending = pending },
            TestContext.Current.CancellationToken);
        return kit;
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "AG-05")]
    public async Task Run_WtsAllSixStepsSucceededNoConsent_Ready()
    {
        var (steps, calls) = RecordingSteps(CleanupStepNames.CanonicalOrder);
        await using var kit = await StartWtsAsync(acknowledged: false, steps);

        Assert.True(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal(CleanupStepNames.CanonicalOrder, calls);
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.Null(FailureCode(await kit.EventsAsync()));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_WtsFiveStepsNoConsent_CleanupIncomplete()
    {
        var (steps, _) = RecordingSteps(CleanupStepNames.CanonicalOrder.Where(n => n != CleanupStepNames.CleanLauncherData));
        await using var kit = await StartWtsAsync(acknowledged: false, steps);

        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal("cleanup-incomplete", FailureCode(await kit.EventsAsync()));
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_WtsAllSixStepsWithConsent_ReadyConsentIgnored()
    {
        var (steps, _) = RecordingSteps(CleanupStepNames.CanonicalOrder);
        var logs = new Microsoft.Extensions.Logging.Testing.FakeLogCollector();
        await using var kit = await StartWtsAsync(acknowledged: true, steps);
        using var runner = new CleanupRunner(
            kit.Journal, kit.State, kit.Clock, kit.Time, steps, kit.OptionsValue,
            new Microsoft.Extensions.Logging.Testing.FakeLogger<CleanupRunner>(logs));

        Assert.True(await runner.RunAsync(TestContext.Current.CancellationToken));
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1610 && r.Level == Microsoft.Extensions.Logging.LogLevel.Information);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1608);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "NF-09")]
    public void Validator_StepsOutOfCanonicalOrder_Fails()
    {
        var reversed = AgentUnit.Options(o =>
        {
            foreach (var name in CleanupStepNames.CanonicalOrder.Reverse())
            {
                o.Cleanup.Steps.Add(name);
            }
        }).Value;
        var subset = AgentUnit.Options(o =>
        {
            o.Cleanup.Steps.Add(CleanupStepNames.CloseClientApplications);
            o.Cleanup.Steps.Add(CleanupStepNames.DeleteClientProfile);
        }).Value;

        Assert.Contains(Underdome.Agent.Configuration.AgentOptionsValidator.Collect(reversed, "Development"), f => f.Contains("ordine", StringComparison.Ordinal));
        Assert.DoesNotContain(Underdome.Agent.Configuration.AgentOptionsValidator.Collect(subset, "Development"), f => f.Contains("ordine", StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("DeleteClientProfile", 0, true)]
    [InlineData("DeleteClientProfile", 901, true)]
    [InlineData("PassoInventato", 60, true)]
    [InlineData("AwaitFreshClientSession", 900, false)]
    public void Validator_StepTimeouts_Checked(string step, int seconds, bool fails)
    {
        var options = AgentUnit.Options(o => o.Cleanup.StepTimeouts[step] = seconds).Value;

        var failures = Underdome.Agent.Configuration.AgentOptionsValidator.Collect(options, "Development");

        Assert.Equal(fails, failures.Any(f => f.Contains("StepTimeouts", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    public async Task Run_StepTimeoutsOverrideDefault()
    {
        // StepTimeoutSeconds = 60, ma il passo ha 120 s: a 61 s non e' ancora oltre il tempo.
        var gate = new TaskCompletionSource<CleanupStepResult>();
        var step = new FakeCleanupStep(CleanupStepNames.DeleteClientProfile, _ => gate.Task);
        await using var kit = new AgentUnit.Kit(
            T0,
            o =>
            {
                o.SessionMode = Underdome.Agent.Configuration.AgentSessionMode.Wts;
                o.Cleanup.PartialCleanupAcknowledged = true;
                o.Cleanup.Steps.Add(step.Name);
                o.Cleanup.StepTimeouts[step.Name] = 120;
            },
            [step]);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Cleaning }, TestContext.Current.CancellationToken);

        var run = kit.Cleanup.RunAsync(TestContext.Current.CancellationToken);
        await Underdome.Server.Tests.Support.TimerTimeProvider.WaitUntilAsync(() => kit.Time.PendingTimers > 0, "timer del passo");
        kit.Time.Advance(TimeSpan.FromSeconds(61));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);
        kit.Time.Advance(TimeSpan.FromSeconds(60));

        Assert.False(await run);
        Assert.Equal("step-timeout", FailureCode(await kit.EventsAsync()));
    }

    [Fact]
    [Trait("Req", "Q70")]
    [Trait("Req", "Q69")]
    public async Task Run_CurrentUserSixRealSteps_NoPlatformCallsCleanupIncomplete()
    {
        using var steps = new CleanupStepKit(mode: Underdome.Agent.Configuration.AgentSessionMode.CurrentUser);
        var all = steps.AllSteps();
        await using var kit = await StartAsync(acknowledged: false, all);

        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0, steps.PlatformCalls);
        Assert.Equal("cleanup-incomplete", FailureCode(await kit.EventsAsync()));
    }

    [Fact]
    [Trait("Req", "Q70")]
    public async Task Steps_CurrentUserCalledDirectly_SkipWithoutPlatformCalls()
    {
        using var steps = new CleanupStepKit(mode: Underdome.Agent.Configuration.AgentSessionMode.CurrentUser);
        steps.Wts.Add(1, "Cliente", WtsSessionState.Active);
        steps.ProfileList.Keys.Add(CleanupStepKit.ClientSid.Value);
        var callsBefore = steps.Wts.Calls;

        foreach (var step in steps.AllSteps().Skip(1))
        {
            Assert.True((await step.RunAsync(TestContext.Current.CancellationToken)).Succeeded, step.Name);
        }

        Assert.Equal(callsBefore, steps.Wts.Calls);
        Assert.Equal(0, steps.PlatformCalls);
        Assert.Equal(5, steps.Logs.GetSnapshot().Count(r => r.Id.Id == 1611));
    }

    [Fact]
    [Trait("Req", "CV-02")]
    public async Task Boot_RestartAfterStep3_CleanupRepeatedFromStep1()
    {
        var (steps, calls) = RecordingSteps(CleanupStepNames.CanonicalOrder);
        await using var kit = await StartWtsAsync(acknowledged: false, steps, pending: true);

        // Riavvio simulato a meta' pulizia (CleanupPending = 1 nel journal): il server non risponde, decide il journal.
        await kit.Boot().RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CleanupStepNames.CanonicalOrder, calls);
        Assert.Equal(StationState.Ready, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        Assert.False((await kit.State.GetAsync(TestContext.Current.CancellationToken)).CleanupPending);
    }

    [Fact]
    [Trait("Req", "D-22")]
    public async Task Run_RetryCleanupAfterFailure_RepeatsAllSteps()
    {
        var calls = new List<string>();
        var failOnce = true;
        var steps = CleanupStepNames.CanonicalOrder.Select(name => (ICleanupStep)new FakeCleanupStep(name, _ =>
        {
            calls.Add(name);
            if (name == CleanupStepNames.DeleteClientProfile && failOnce)
            {
                failOnce = false;
                return Task.FromResult(CleanupStepResult.Failure("profile-remnants"));
            }

            return Task.FromResult(CleanupStepResult.Success);
        })).ToArray();
        await using var kit = await StartWtsAsync(acknowledged: false, steps);
        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        calls.Clear();

        // "Riprova pulizia" (D-22): Bloccata → Pulizia, poi tutti i passi da capo.
        var applied = await kit.State.ApplyAsync(Underdome.Domain.Stations.StationTrigger.RetryCleanup, Underdome.Domain.Stations.ActorType.Operator, s => s, TestContext.Current.CancellationToken);
        Assert.True(applied.IsSuccess);
        Assert.True(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        Assert.Equal(CleanupStepNames.CanonicalOrder, calls);
    }

    // ---- Piano 078, par. 5.2, criterio 4: salto del controllo dei reindirizzamenti per una sola pulizia. ----

    /// <summary>
    /// Percorso in <c>Wts</c> con il passo vero <c>InspectProfileRedirections</c> (hive finto con <c>TEMP</c> fuori dal profilo) che
    /// condivide lo stato della pulizia con il percorso, seguito da un passo finto al posto del logout.
    /// </summary>
    private static async Task<(AgentUnit.Kit Kit, CleanupStepKit Steps)> StartWithInspectAsync(Func<CancellationToken, Task<CleanupStepResult>>? logoff = null)
    {
        var steps = new CleanupStepKit();
        var profile = steps.Temp.Combine(@"Users\Cliente");
        Directory.CreateDirectory(profile);
        steps.Locator.Profile = () => CleanupStepKit.Profile(profile, T0);
        steps.Hive.Values = [new UserHiveValue(InspectProfileRedirectionsStep.EnvironmentKey, "TEMP", @"D:\t")];
        InspectProfileRedirectionsStep? inspect = null;
        var inspectStep = new FakeCleanupStep(CleanupStepNames.InspectProfileRedirections, ct => inspect!.RunAsync(ct));
        var logoffStep = new FakeCleanupStep(CleanupStepNames.LogoffClientSession, logoff ?? (_ => Task.FromResult(CleanupStepResult.Success)));
        var kit = new AgentUnit.Kit(
            T0,
            o =>
            {
                o.SessionMode = Underdome.Agent.Configuration.AgentSessionMode.Wts;
                o.Cleanup.PartialCleanupAcknowledged = true;
                o.Cleanup.Steps.Add(CleanupStepNames.InspectProfileRedirections);
                o.Cleanup.Steps.Add(CleanupStepNames.LogoffClientSession);
            },
            [inspectStep, logoffStep]);
        inspect = steps.Inspect(kit.RunState);
        await kit.Journal.InitializeAsync(TestContext.Current.CancellationToken);
        await kit.Journal.SaveStateAsync(LocalStationState.Initial(T0) with { State = StationState.Cleaning }, TestContext.Current.CancellationToken);
        return (kit, steps);
    }

    [Fact]
    [Trait("Req", "D-22")]
    public async Task Run_SkipRequested_OneCleanupOnly()
    {
        var (kit, steps) = await StartWithInspectAsync();
        await using var _ = kit;
        using var __ = steps;
        kit.RunState.RequestRedirectionCheckSkip(Guid.NewGuid());

        Assert.True(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, steps.Hive.Calls);
        Assert.Single(steps.Logs.GetSnapshot(), r => r.Id.Id == 1635);
        Assert.Null(kit.RunState.RedirectionCheckSkipCommandId);

        // Seconda pulizia senza nuovo comando: controllo attivo.
        await kit.State.AlignAsync(
            Underdome.Domain.Stations.StationTrigger.RetryCleanup, Underdome.Domain.Stations.ActorType.Operator, StationState.Cleaning, null,
            new CommandOutcomeRecord(Guid.NewGuid(), CommandType.RetryCleanup, CommandOutcome.Succeeded, null, T0),
            TestContext.Current.CancellationToken);
        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal("profile-redirected", FailureCode(await kit.EventsAsync()));
        Assert.Equal(1, steps.Hive.Calls);
    }

    [Fact]
    [Trait("Req", "D-22")]
    public async Task Run_SkipRequestedButStateNotCleaning_SkipDiscarded()
    {
        var (kit, steps) = await StartWithInspectAsync();
        await using var _ = kit;
        using var __ = steps;

        // Prima pulizia (con controllo) fallita: Bloccata. Una richiesta di pulizia ora non parte e il salto si scarta.
        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(StationState.Blocked, (await kit.State.GetAsync(TestContext.Current.CancellationToken)).State);
        kit.RunState.RequestRedirectionCheckSkip(Guid.NewGuid());
        Assert.False(await kit.Cleanup.RunAsync(TestContext.Current.CancellationToken));

        kit.RunState.BeginCleanup(T0);
        Assert.Null(kit.RunState.RedirectionCheckSkipCommandId);
        Assert.DoesNotContain(steps.Logs.GetSnapshot(), r => r.Id.Id == 1635);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "D-22")]
    public async Task Run_SkipRequested_RestartAfterLogoff_RepeatedCleanupChecksAgain()
    {
        // Riavvio simulato a meta' del passo 3: l'arresto annulla il percorso; il salto non e' mai nel journal.
        using var crash = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (kit, steps) = await StartWithInspectAsync(async ct =>
        {
            await crash.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return CleanupStepResult.Success;
        });
        await using var _ = kit;
        using var __ = steps;
        kit.RunState.RequestRedirectionCheckSkip(Guid.NewGuid());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => kit.Cleanup.RunAsync(crash.Token));
        Assert.Equal(0, steps.Hive.Calls);
        var pending = await kit.Journal.GetStateAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.Cleaning, pending!.State);
        Assert.True(pending.CleanupPending);

        // Nuovo processo: stato della pulizia nuovo, stesso journal; la pulizia ripetuta (CV-02) controlla di nuovo.
        var restartedState = new CleanupRunState();
        var inspect = steps.Inspect(restartedState);
        var logoff = new FakeCleanupStep(CleanupStepNames.LogoffClientSession, _ => Task.FromResult(CleanupStepResult.Success));
        using var restarted = new CleanupRunner(
            kit.Journal, kit.State, kit.Clock, kit.Time, [inspect, logoff], kit.OptionsValue,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CleanupRunner>.Instance, restartedState);

        Assert.False(await restarted.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, steps.Hive.Calls);
        Assert.Equal("profile-redirected", FailureCode(await kit.EventsAsync()));
    }
}
