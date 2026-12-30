using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: SC-10, CV-01, CV-02, D-22, AG-03, TR-04, NF-04 - piano 050, criteri 4-8: CleanupStarted ricevuto con la
// postazione Bloccata si collega al "Riprova pulizia" del gestore quando l'esito del comando si e' perso.
public sealed class RetryCleanupReconciliationTests
{
    private const string CorrelatedReason = "event:CleanupStarted:retry-correlated";
    private const int CleanupStartedWhileBlockedEventId = 1364;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Piano 074: servizio di scadenza dei comandi di fatto fermo (giro ogni ora), cosi' i comandi oltre
    /// <c>ExpiresAt</c> restano <c>Pending</c>/<c>Delivered</c> come prima del passaggio di <c>ExpireDueAsync</c>.</summary>
    private static readonly Dictionary<string, string?> NoExpirySweep = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Commands:SweepIntervalSeconds"] = "3600",
    };

    private sealed class Scenario : IAsyncDisposable
    {
        private long _sequence;

        private Scenario(TimerTimeProvider time, UnderdomeServerFactory factory, FakeAgent agent, Guid stationId)
        {
            Time = time;
            Factory = factory;
            Agent = agent;
            StationId = stationId;
        }

        public TimerTimeProvider Time { get; }

        public UnderdomeServerFactory Factory { get; }

        public FakeAgent Agent { get; }

        public Guid StationId { get; }

        public Guid OperatorId { get; } = Guid.CreateVersion7(TestData.T0);

        public static async Task<Scenario> BlockedAsync(IDictionary<string, string?>? settings = null)
        {
            var time = new TimerTimeProvider(TestData.T0);
            var factory = AgentTestHost.Create(time, settings);
            var enrolled = await FakeAgent.EnrollAsync(factory, 1);
            using (var scope = factory.Services.CreateScope())
            {
                var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
                await CommandValidationTests.TransitionToAsync(state, enrolled.StationId, StationState.Blocked, Ct);
            }

            var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
            await agent.HelloAsync();
            return new Scenario(time, factory, agent, enrolled.StationId);
        }

        /// <summary>Piano 056: postazione Bloccata e non in linea; il "Riprova pulizia" resta Pending, scade
        /// (mai consegnato) e solo dopo l'agente si collega.</summary>
        public static async Task<(Scenario Scenario, Guid CommandId)> BlockedWithExpiredUndeliveredRetryAsync()
        {
            var time = new TimerTimeProvider(TestData.T0);
            var factory = AgentTestHost.Create(time);
            var enrolled = await FakeAgent.EnrollAsync(factory, 1);
            var operatorId = Guid.CreateVersion7(TestData.T0);
            Guid commandId;
            using (var scope = factory.Services.CreateScope())
            {
                var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
                await CommandValidationTests.TransitionToAsync(state, enrolled.StationId, StationState.Blocked, Ct);
                var issued = await scope.ServiceProvider.GetRequiredService<ICommandService>()
                    .IssueAsync(enrolled.StationId, CommandType.RetryCleanup, null, Actor.Operator(operatorId), Ct);
                Assert.True(issued.IsIssued);
                commandId = issued.CommandId!.Value;
            }

            time.Advance(TimeSpan.FromSeconds(31));
            using (var scope = factory.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<ICommandService>().ExpireDueAsync(Ct);
            }

            var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
            await agent.HelloAsync();
            return (new Scenario(time, factory, agent, enrolled.StationId), commandId);
        }

        /// <summary>Piano 074: postazione Bloccata e non in linea; il "Riprova pulizia" resta Pending e l'orologio passa
        /// la scadenza senza che <c>ExpireDueAsync</c> giri (servizio di scadenza fermo); solo dopo l'agente si collega.</summary>
        public static async Task<(Scenario Scenario, Guid CommandId)> BlockedWithOverduePendingRetryAsync()
        {
            var time = new TimerTimeProvider(TestData.T0);
            var factory = AgentTestHost.Create(time, NoExpirySweep);
            var enrolled = await FakeAgent.EnrollAsync(factory, 1);
            var operatorId = Guid.CreateVersion7(TestData.T0);
            Guid commandId;
            using (var scope = factory.Services.CreateScope())
            {
                var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
                await CommandValidationTests.TransitionToAsync(state, enrolled.StationId, StationState.Blocked, Ct);
                var issued = await scope.ServiceProvider.GetRequiredService<ICommandService>()
                    .IssueAsync(enrolled.StationId, CommandType.RetryCleanup, null, Actor.Operator(operatorId), Ct);
                Assert.True(issued.IsIssued);
                commandId = issued.CommandId!.Value;
            }

            time.Advance(TimeSpan.FromSeconds(31));
            var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
            await agent.HelloAsync();
            return (new Scenario(time, factory, agent, enrolled.StationId), commandId);
        }

        public async Task<Guid> IssueRetryCleanupAsync()
        {
            using var scope = Factory.Services.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(StationId, CommandType.RetryCleanup, null, Actor.Operator(OperatorId), Ct);
            Assert.True(issued.IsIssued);
            return issued.CommandId!.Value;
        }

        /// <summary>Piano 076: "Riprova pulizia" con salto del controllo dei reindirizzamenti, dopo un avviso
        /// <c>CleanupFailed</c> con <c>errorCode = profile-redirected</c>.</summary>
        public async Task<Guid> IssueRetryCleanupSkippingRedirectionCheckAsync()
        {
            await Factory.WithDbAsync(async db =>
            {
                var now = Time.GetUtcNow();
                db.Alerts.Add(new Alert
                {
                    Id = Guid.CreateVersion7(now),
                    StationId = StationId,
                    Type = AlertType.CleanupFailed,
                    CreatedAt = now,
                    DetailsJson = JsonDefaults.Serialize(new { stationId = StationId, stationNumber = 1, errorCode = "profile-redirected" }),
                });
                return await db.SaveChangesAsync(Ct);
            });

            using var scope = Factory.Services.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(StationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(OperatorId), Ct);
            Assert.True(issued.IsIssued);
            return issued.CommandId!.Value;
        }

        public async Task<CompleteOutcome> CompleteAsync(Guid commandId, CommandOutcome outcome)
        {
            using var scope = Factory.Services.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            return await commands.CompleteAsync(StationId, new CommandResultMessage(commandId, outcome, null), Ct);
        }

        public AgentEvent NextEvent(AgentEventType type, AgentEventPayload? payload = null)
        {
            var now = Time.GetUtcNow();
            return new AgentEvent(Guid.CreateVersion7(now), ++_sequence, type, now, payload);
        }

        /// <summary>Avanza l'orologio a passi di 10 s con un heartbeat a ogni passo, cosi' la connessione dell'agente
        /// resta in linea (Agents:OfflineAfterSeconds).</summary>
        public async Task AdvanceOnlineAsync(TimeSpan total)
        {
            var step = TimeSpan.FromSeconds(10);
            while (total > TimeSpan.Zero)
            {
                var next = total < step ? total : step;
                Time.Advance(next);
                total -= next;
                await Agent.HeartbeatAsync(StationState.Blocked);
            }
        }

        public List<string?> CleanupStartedWhileBlockedReasons() => Factory.Logs.GetSnapshot()
            .Where(r => r.Id.Id == CleanupStartedWhileBlockedEventId)
            .Select(r => r.StructuredState?.FirstOrDefault(kv => kv.Key == "Reason").Value)
            .ToList();

        public Task<StationState> StateAsync() => Factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == StationId)
            .Select(s => s.CurrentState)
            .SingleAsync(Ct));

        public Task<Command> CommandAsync(Guid id) => Factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == id, Ct));

        public Task<List<StationStateEvent>> StateEventsAsync() => Factory.WithDbAsync(db => db.StationStateEvents.AsNoTracking()
            .Where(e => e.StationId == StationId)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .ToListAsync(Ct));

        public Task<List<AuditEntry>> AuditAsync(string action) => Factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == action)
            .ToListAsync(Ct));

        public async ValueTask DisposeAsync()
        {
            await Agent.DisposeAsync();
            await Factory.DisposeAsync();
        }
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-01")]
    [Trait("Req", "D-22")]
    [Trait("Req", "NF-06")]
    public async Task EventsBeforeResult_PendingCommand_BlockedCleaningReady_CommandSucceeded_LateResultAlreadyFinal()
    {
        await using var s = await Scenario.BlockedAsync();
        var commandId = await s.IssueRetryCleanupAsync();
        s.Time.Advance(TimeSpan.FromSeconds(2));
        var eventsBefore = (await s.StateEventsAsync()).Count;

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        Assert.Equal(succeeded.Sequence, ack.LastSequence);
        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.Ready, await s.StateAsync());

        var command = await s.CommandAsync(commandId);
        Assert.Equal(CommandStatus.Succeeded, command.Status);
        Assert.Equal(s.Time.GetUtcNow(), command.CompletedAt);

        // Stesso OccurredAt per i due passaggi (orologio finto fermo): si riconoscono dal trigger, non dall'ordine.
        var stateEvents = await s.StateEventsAsync();
        Assert.Equal(eventsBefore + 2, stateEvents.Count);
        var retry = Assert.Single(stateEvents, e => e.Trigger == StationTrigger.RetryCleanup);
        Assert.Equal((StationState.Blocked, StationState.Cleaning), (retry.FromState, retry.ToState));
        var ready = Assert.Single(stateEvents, e => e.Trigger == StationTrigger.CleanupSucceeded && e.OccurredAt == s.Time.GetUtcNow());
        Assert.Equal((StationState.Cleaning, StationState.Ready), (ready.FromState, ready.ToState));

        // Criterio 8: autore il gestore che ha emesso il comando, motivo dedicato.
        Assert.Equal(ActorType.Operator, retry.ActorType);
        Assert.Equal(s.OperatorId, retry.ActorId);
        Assert.Equal(CorrelatedReason, retry.Reason);

        var completed = Assert.Single(await s.AuditAsync(AuditActions.CommandCompleted), a => a.TargetId == commandId.ToString());
        Assert.Contains("\"via\":\"event:CleanupStarted\"", completed.DetailsJson, StringComparison.Ordinal);
        Assert.Contains(started.EventId.ToString(), completed.DetailsJson, StringComparison.Ordinal);
        Assert.Empty(await s.AuditAsync(AuditActions.RetryCleanupReconciled));

        // Esito rimandato dopo gli eventi: AlreadyFinal, nessuna terza transizione.
        Assert.Equal(CompleteOutcome.AlreadyFinal, await s.CompleteAsync(commandId, CommandOutcome.Succeeded));
        await s.Agent.CommandResultAsync(commandId, CommandOutcome.Succeeded);
        Assert.Equal(StationState.Ready, await s.StateAsync());
        Assert.Equal(stateEvents.Count, (await s.StateEventsAsync()).Count);
        Assert.Single(await s.AuditAsync(AuditActions.CommandCompleted), a => a.TargetId == commandId.ToString());
    }

    // Req: D-22, CV-02 - piano 076, criterio 6: il payload RetryCleanupPayload(true) non cambia la correlazione
    // RetryCleanup <-> CleanupStarted.
    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-06")]
    public async Task SkipRedirectionCheckPayload_EventsBeforeResult_CorrelatedAsBefore_ReadyAndSucceeded()
    {
        await using var s = await Scenario.BlockedAsync();
        var commandId = await s.IssueRetryCleanupSkippingRedirectionCheckAsync();
        Assert.NotNull((await s.CommandAsync(commandId)).PayloadJson);
        s.Time.Advance(TimeSpan.FromSeconds(2));

        var ack = await s.Agent.ReportEventsAsync(s.NextEvent(AgentEventType.CleanupStarted), s.NextEvent(AgentEventType.CleanupSucceeded));

        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.Ready, await s.StateAsync());
        Assert.Equal(CommandStatus.Succeeded, (await s.CommandAsync(commandId)).Status);
        var retry = Assert.Single(await s.StateEventsAsync(), e => e.Trigger == StationTrigger.RetryCleanup);
        Assert.Equal(CorrelatedReason, retry.Reason);
        Assert.Equal(s.OperatorId, retry.ActorId);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-01")]
    public async Task EventsAfterCommandExpired_StillReady_CommandStaysExpired_ReconciledAudit()
    {
        await using var s = await Scenario.BlockedAsync();
        var commandId = await s.IssueRetryCleanupAsync();

        s.Time.Advance(TimeSpan.FromSeconds(31));
        using (var scope = s.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandService>().ExpireDueAsync(Ct);
        }

        Assert.Equal(CommandStatus.Expired, (await s.CommandAsync(commandId)).Status);

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.Ready, await s.StateAsync());
        var command = await s.CommandAsync(commandId);
        Assert.Equal(CommandStatus.Expired, command.Status);

        var reconciled = Assert.Single(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
        Assert.Contains(commandId.ToString(), reconciled.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("\"commandStatus\":\"Expired\"", reconciled.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain(await s.AuditAsync(AuditActions.CommandCompleted), a => a.TargetId == commandId.ToString());

        var correlated = Assert.Single(await s.StateEventsAsync(), e => e.Reason == CorrelatedReason);
        Assert.Equal(ActorType.Operator, correlated.ActorType);
        Assert.Equal(s.OperatorId, correlated.ActorId);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "CV-01")]
    public async Task ResultBeforeEvents_Unchanged_SingleBlockedToCleaning_NoReconciled()
    {
        await using var s = await Scenario.BlockedAsync();
        var commandId = await s.IssueRetryCleanupAsync();

        await s.Agent.CommandResultAsync(commandId, CommandOutcome.Succeeded);
        Assert.Equal(StationState.Cleaning, await s.StateAsync());

        var ack = await s.Agent.ReportEventsAsync(
            s.NextEvent(AgentEventType.CleanupStarted),
            s.NextEvent(AgentEventType.CleanupSucceeded));

        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.Ready, await s.StateAsync());
        var retry = Assert.Single(await s.StateEventsAsync(), e => e.Trigger == StationTrigger.RetryCleanup);
        Assert.Equal("command:RetryCleanup", retry.Reason);
        Assert.Equal(StationState.Blocked, retry.FromState);
        Assert.DoesNotContain(await s.StateEventsAsync(), e => e.Reason == CorrelatedReason);
        Assert.Empty(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
        Assert.Single(await s.AuditAsync(AuditActions.CommandCompleted), a => a.TargetId == commandId.ToString());
        Assert.Equal(CommandStatus.Succeeded, (await s.CommandAsync(commandId)).Status);
    }

    public enum NoUnlockCase
    {
        NoCommand,
        CommandOlderThanBlock,
        CommandRejected,
        CommandFailed,
        CommandWithoutIssuer,
    }

    [Theory]
    [InlineData(NoUnlockCase.NoCommand)]
    [InlineData(NoUnlockCase.CommandOlderThanBlock)]
    [InlineData(NoUnlockCase.CommandRejected)]
    [InlineData(NoUnlockCase.CommandFailed)]
    [InlineData(NoUnlockCase.CommandWithoutIssuer)]
    [Trait("Req", "SC-10")]
    [Trait("Req", "D-22")]
    public async Task NoValidRetryCleanup_NoFreeUnlock_StaysBlocked_CleanupSucceededRejected(NoUnlockCase scenario)
    {
        await using var s = await Scenario.BlockedAsync();
        switch (scenario)
        {
            case NoUnlockCase.NoCommand:
                break;
            case NoUnlockCase.CommandOlderThanBlock:
            {
                // Comando emesso, poi la postazione rientra in Bloccata dopo un'altra pulizia fallita: il comando e' vecchio.
                await s.IssueRetryCleanupAsync();
                s.Time.Advance(TimeSpan.FromSeconds(2));
                using var scope = s.Factory.Services.CreateScope();
                var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
                Assert.True((await state.ApplyAsync(s.StationId, StationTrigger.RetryCleanup, Actor.Operator(s.OperatorId), null, Ct)).IsSuccess);
                Assert.True((await state.ApplyAsync(s.StationId, StationTrigger.CleanupFailed, Actor.Agent(s.StationId), null, Ct)).IsSuccess);
                s.Time.Advance(TimeSpan.FromSeconds(2));
                break;
            }

            case NoUnlockCase.CommandRejected:
                Assert.Equal(CompleteOutcome.Completed, await s.CompleteAsync(await s.IssueRetryCleanupAsync(), CommandOutcome.Rejected));
                break;
            case NoUnlockCase.CommandFailed:
                Assert.Equal(CompleteOutcome.Completed, await s.CompleteAsync(await s.IssueRetryCleanupAsync(), CommandOutcome.Failed));
                break;
            case NoUnlockCase.CommandWithoutIssuer:
            {
                var now = s.Time.GetUtcNow();
                await s.Factory.WithDbAsync(async db =>
                {
                    db.Commands.Add(new Command
                    {
                        Id = Guid.CreateVersion7(now),
                        StationId = s.StationId,
                        Type = CommandType.RetryCleanup,
                        IssuedAt = now,
                        ExpiresAt = now.AddSeconds(30),
                        IssuedBy = null,
                        Status = CommandStatus.Delivered,
                    });
                    return await db.SaveChangesAsync(Ct);
                });
                break;
            }
        }

        Assert.Equal(StationState.Blocked, await s.StateAsync());
        var eventsBefore = (await s.StateEventsAsync()).Count;

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        Assert.Equal(succeeded.Sequence, ack.LastSequence);
        var rejected = Assert.Single(ack.Rejected);
        Assert.Equal(succeeded.EventId, rejected.EventId);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, rejected.Reason);
        Assert.Equal(StationState.Blocked, await s.StateAsync());
        Assert.Equal(eventsBefore, (await s.StateEventsAsync()).Count);
        Assert.Empty(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
        Assert.Single(await s.AuditAsync(AuditActions.CleanupStarted));
        Assert.Contains(s.Factory.Logs.GetSnapshot(), r => r.Id.Id == CleanupStartedWhileBlockedEventId);
        Assert.Equal(RetryCleanupCorrelation.ReasonNoCandidate, Assert.Single(s.CleanupStartedWhileBlockedReasons()));
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    public async Task CorrelatedThenCleanupFailed_BackToBlocked_WithAlert()
    {
        await using var s = await Scenario.BlockedAsync();
        var commandId = await s.IssueRetryCleanupAsync();

        var ack = await s.Agent.ReportEventsAsync(
            s.NextEvent(AgentEventType.CleanupStarted),
            s.NextEvent(AgentEventType.CleanupFailed, new CleanupFailedPayload("x-failed")));

        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.Blocked, await s.StateAsync());
        Assert.Equal(CommandStatus.Succeeded, (await s.CommandAsync(commandId)).Status);

        // TransitionToAsync ha gia' scritto un CleanupFailed a T0 (da Cleaning); quello dell'evento e' il secondo.
        var events = await s.StateEventsAsync();
        Assert.Equal(2, events.Count(e => e.Trigger == StationTrigger.CleanupFailed && e.FromState == StationState.Cleaning));
        var correlated = Assert.Single(events, e => e.Reason == CorrelatedReason);
        Assert.Equal((StationState.Blocked, StationState.Cleaning), (correlated.FromState, correlated.ToState));

        var alerts = await s.Factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == s.StationId && a.Type == AlertType.CleanupFailed)
            .ToListAsync(Ct));
        var alert = Assert.Single(alerts);
        Assert.Contains("x-failed", alert.DetailsJson, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ Piano 056 (Q95 = A)

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public async Task ExpiredNeverDelivered_NotCorrelated_StaysBlocked_CleanupSucceededRejected_ReasonExpiredNotDelivered()
    {
        var (s, commandId) = await Scenario.BlockedWithExpiredUndeliveredRetryAsync();
        await using var _ = s;

        var command = await s.CommandAsync(commandId);
        Assert.Equal(CommandStatus.Expired, command.Status);
        Assert.Null(command.DeliveredAt);
        var eventsBefore = (await s.StateEventsAsync()).Count;

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        var rejected = Assert.Single(ack.Rejected);
        Assert.Equal(succeeded.EventId, rejected.EventId);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, rejected.Reason);
        Assert.Equal(StationState.Blocked, await s.StateAsync());
        Assert.Equal(eventsBefore, (await s.StateEventsAsync()).Count);
        Assert.Empty(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
        Assert.Equal(CommandStatus.Expired, (await s.CommandAsync(commandId)).Status);
        Assert.Equal(RetryCleanupCorrelation.ReasonExpiredNotDelivered, Assert.Single(s.CleanupStartedWhileBlockedReasons()));
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(200, false)]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public async Task DeliveredThenExpired_CorrelatedOnlyWithinSkewPlusGrace(int secondsAfterExpiry, bool correlated)
    {
        await using var s = await Scenario.BlockedAsync();
        var commandId = await s.IssueRetryCleanupAsync();
        var issued = await s.CommandAsync(commandId);
        Assert.Equal(CommandStatus.Delivered, issued.Status);
        Assert.NotNull(issued.DeliveredAt);

        await s.AdvanceOnlineAsync(issued.ExpiresAt - s.Time.GetUtcNow() + TimeSpan.FromSeconds(1));
        using (var scope = s.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandService>().ExpireDueAsync(Ct);
        }

        Assert.Equal(CommandStatus.Expired, (await s.CommandAsync(commandId)).Status);
        await s.AdvanceOnlineAsync(issued.ExpiresAt + TimeSpan.FromSeconds(secondsAfterExpiry) - s.Time.GetUtcNow());

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        Assert.Equal(succeeded.Sequence, ack.LastSequence);
        Assert.Equal(CommandStatus.Expired, (await s.CommandAsync(commandId)).Status);
        if (correlated)
        {
            Assert.Empty(ack.Rejected);
            Assert.Equal(StationState.Ready, await s.StateAsync());
            var reconciled = Assert.Single(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
            Assert.Contains(commandId.ToString(), reconciled.DetailsJson, StringComparison.Ordinal);
            Assert.Empty(s.CleanupStartedWhileBlockedReasons());
        }
        else
        {
            var rejected = Assert.Single(ack.Rejected);
            Assert.Equal(EventRejectionReason.TransitionNotAllowed, rejected.Reason);
            Assert.Equal(StationState.Blocked, await s.StateAsync());
            Assert.Empty(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
            Assert.Equal(RetryCleanupCorrelation.ReasonExpiredTooLate, Assert.Single(s.CleanupStartedWhileBlockedReasons()));
        }
    }

    // ------------------------------------------------------------------ Piano 074 (N-8)

    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "SC-10")]
    public async Task OverduePendingNeverDelivered_WithoutExpirySweep_NotCorrelated_ReasonExpiredNotDelivered()
    {
        var (s, commandId) = await Scenario.BlockedWithOverduePendingRetryAsync();
        await using var _ = s;

        var command = await s.CommandAsync(commandId);
        Assert.Equal(CommandStatus.Pending, command.Status);
        Assert.Null(command.DeliveredAt);
        Assert.True(s.Time.GetUtcNow() > command.ExpiresAt);
        var eventsBefore = (await s.StateEventsAsync()).Count;

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        Assert.Equal(succeeded.Sequence, ack.LastSequence);
        var rejected = Assert.Single(ack.Rejected);
        Assert.Equal(succeeded.EventId, rejected.EventId);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, rejected.Reason);
        Assert.Equal(StationState.Blocked, await s.StateAsync());
        Assert.Equal(eventsBefore, (await s.StateEventsAsync()).Count);
        Assert.Empty(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
        Assert.DoesNotContain(await s.AuditAsync(AuditActions.CommandCompleted), a => a.TargetId == commandId.ToString());
        Assert.Equal(RetryCleanupCorrelation.ReasonExpiredNotDelivered, Assert.Single(s.CleanupStartedWhileBlockedReasons()));

        // Lo stato salvato non cambia qui: lo porta a Expired ExpireDueAsync (piano 074, par. 5.2).
        Assert.Equal(CommandStatus.Pending, (await s.CommandAsync(commandId)).Status);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-10")]
    public async Task OverdueDelivered_WithoutExpirySweep_EventsWithinLimit_Ready_ReconciledAudit_StatusUnchanged()
    {
        await using var s = await Scenario.BlockedAsync(NoExpirySweep);
        var commandId = await s.IssueRetryCleanupAsync();
        var issued = await s.CommandAsync(commandId);
        Assert.Equal(CommandStatus.Delivered, issued.Status);
        Assert.NotNull(issued.DeliveredAt);

        await s.AdvanceOnlineAsync(issued.ExpiresAt + TimeSpan.FromSeconds(10) - s.Time.GetUtcNow());
        Assert.Equal(CommandStatus.Delivered, (await s.CommandAsync(commandId)).Status);

        var started = s.NextEvent(AgentEventType.CleanupStarted);
        var succeeded = s.NextEvent(AgentEventType.CleanupSucceeded);
        var ack = await s.Agent.ReportEventsAsync(started, succeeded);

        Assert.Equal(succeeded.Sequence, ack.LastSequence);
        Assert.Empty(ack.Rejected);
        Assert.Equal(StationState.Ready, await s.StateAsync());
        Assert.Empty(s.CleanupStartedWhileBlockedReasons());

        var reconciled = Assert.Single(await s.AuditAsync(AuditActions.RetryCleanupReconciled));
        Assert.Contains(commandId.ToString(), reconciled.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("\"commandStatus\":\"Delivered\"", reconciled.DetailsJson, StringComparison.Ordinal);
        Assert.DoesNotContain(await s.AuditAsync(AuditActions.CommandCompleted), a => a.TargetId == commandId.ToString());

        // Comando scaduto: non si chiude come Succeeded; lo stato salvato resta finche' passa ExpireDueAsync.
        Assert.Equal(CommandStatus.Delivered, (await s.CommandAsync(commandId)).Status);

        var correlated = Assert.Single(await s.StateEventsAsync(), e => e.Reason == CorrelatedReason);
        Assert.Equal(ActorType.Operator, correlated.ActorType);
        Assert.Equal(s.OperatorId, correlated.ActorId);
    }
}
