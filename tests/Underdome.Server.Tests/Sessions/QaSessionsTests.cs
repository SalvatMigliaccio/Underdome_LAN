using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Tests.Sessions;

// Req: TR-01, TR-02, TR-03, TR-04, TR-05, TR-06, CV-01, CV-03, D-08, D-19, D-23, PN-06, PN-07, PN-09, NF-06
// Verifiche indipendenti QA (piano 012): notifiche SessionUpdated, consegna comandi (Delivered),
// integrita' transazionale su errori/rollback, casi limite AccessRequests/SettleBill/MarkPaid/GameEvents,
// deserializzazione e calcolo SessionBilling per GapDetected/GapResolved/Adjusted.
public sealed class QaSessionsTests
{
    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-05")]
    [Trait("Req", "D-08")]
    [Trait("Req", "D-19")]
    public async Task OnlineLifecycle_DispatchesDeliveredCommandsAndSessionUpdatedAtEveryStep()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        var op = Actor.Operator(opId);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var stationId = enrolled.StationId;
        await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        await using var _ = agent;

        // 1. Apertura sessione -> comando OpenSession Delivered + SessionUpdated(Open, TimeStartedAt=null, IsPaused=false)
        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;
        Assert.NotNull(opened.CommandId);

        var openCmd = await WaitForCommandAsync(agent, CommandType.OpenSession);
        Assert.Equal(opened.CommandId.Value, openCmd.CommandId);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, opened.CommandId.Value, ct));

        var viewAfterOpen = await WaitForSessionViewAsync(agent);
        Assert.Equal(sessionId, viewAfterOpen.SessionId);
        Assert.Equal(SessionStatusView.Open, viewAfterOpen.Status);
        Assert.Null(viewAfterOpen.TimeStartedAt);
        Assert.False(viewAfterOpen.IsPaused);
        Assert.Equal(0L, viewAfterOpen.EffectiveSeconds);
        Assert.Equal(150L, viewAfterOpen.AmountCents);
        Assert.Equal(PaymentStatusView.Unpaid, viewAfterOpen.PaymentStatus);

        // 2. Primo gioco a T0+10m -> SessionUpdated(TimeStartedAt=T0+10m)
        time.Advance(TimeSpan.FromMinutes(10));
        var firstGameAt = time.GetUtcNow();
        var game1 = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(firstGameAt),
                firstGameAt,
                sequence: 1,
                SessionTestHelpers.Game(sessionId, "cs2.exe"),
                ct));
        Assert.True(game1.IsOk);

        var viewAfterGame = await WaitForSessionViewAsync(agent);
        Assert.Equal(sessionId, viewAfterGame.SessionId);
        Assert.Equal(firstGameAt, viewAfterGame.TimeStartedAt);
        Assert.False(viewAfterGame.IsPaused);

        // 3. Pausa a T0+30m -> comando PauseSession Delivered + SessionUpdated(IsPaused=true)
        time.Advance(TimeSpan.FromMinutes(20));
        var paused = await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct));
        Assert.True(paused.IsOk);
        Assert.NotNull(paused.CommandId);

        var pauseCmd = await WaitForCommandAsync(agent, CommandType.PauseSession);
        Assert.Equal(paused.CommandId.Value, pauseCmd.CommandId);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, paused.CommandId.Value, ct));

        var viewAfterPause = await WaitForSessionViewAsync(agent);
        Assert.True(viewAfterPause.IsPaused);
        Assert.Equal(1200L, viewAfterPause.EffectiveSeconds);

        // 4. Ripresa a T0+45m -> comando ResumeSession Delivered + SessionUpdated(IsPaused=false)
        time.Advance(TimeSpan.FromMinutes(15));
        var resumed = await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct));
        Assert.True(resumed.IsOk);
        Assert.NotNull(resumed.CommandId);

        var resumeCmd = await WaitForCommandAsync(agent, CommandType.ResumeSession);
        Assert.Equal(resumed.CommandId.Value, resumeCmd.CommandId);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, resumed.CommandId.Value, ct));

        var viewAfterResume = await WaitForSessionViewAsync(agent);
        Assert.False(viewAfterResume.IsPaused);
        Assert.Equal(1200L, viewAfterResume.EffectiveSeconds);

        // 5. Chiusura a T0+70m (20+25=45 min effettivi -> 225 c) -> EndSession Delivered + SessionUpdated(Closed)
        time.Advance(TimeSpan.FromMinutes(25));
        var ended = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.NotNull(ended.CommandId);

        var endCmd = await WaitForCommandAsync(agent, CommandType.EndSession);
        Assert.Equal(ended.CommandId.Value, endCmd.CommandId);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, ended.CommandId.Value, ct));

        var viewAfterEnd = await WaitForSessionViewAsync(agent);
        Assert.Equal(SessionStatusView.Closed, viewAfterEnd.Status);
        Assert.False(viewAfterEnd.IsPaused);
        Assert.Equal(2700L, viewAfterEnd.EffectiveSeconds);
        Assert.Equal(225L, viewAfterEnd.AmountCents);
        Assert.Equal(PaymentStatusView.Unpaid, viewAfterEnd.PaymentStatus);

        // 6. SettleBillAsync(paid: true) -> BeginCleanup (scadenza 10 min, Q28) Delivered + SessionUpdated(Paid)
        var settledAt = time.GetUtcNow();
        var settled = await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: true, op, ct));
        Assert.True(settled.IsOk);
        Assert.NotNull(settled.CommandId);

        var cleanupCmd = await WaitForCommandAsync(agent, CommandType.BeginCleanup);
        Assert.Equal(settled.CommandId.Value, cleanupCmd.CommandId);
        Assert.Equal(settledAt.AddMinutes(10), cleanupCmd.ExpiresAt);
        Assert.Equal(sessionId, Assert.IsType<SessionPayload>(cleanupCmd.Payload).SessionId);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, settled.CommandId.Value, ct));

        var viewAfterSettle = await WaitForSessionViewAsync(agent);
        Assert.Equal(SessionStatusView.Closed, viewAfterSettle.Status);
        Assert.Equal(PaymentStatusView.Paid, viewAfterSettle.PaymentStatus);
        Assert.Equal(225L, viewAfterSettle.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-08")]
    [Trait("Req", "CV-01")]
    public async Task FailedOperations_DispatchNothingAndLeaveNoDirtyRows()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        // 1. Postazione 1 in stato Off ma connessa -> OpenSessionAsync restituisce InvalidState, nessun comando/sessione/SessionUpdated.
        var enrolledOff = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await using var agentOff = await FakeAgent.ConnectAsync(factory, enrolledOff.Token);
        await agentOff.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        var openFromOff = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(enrolledOff.StationId, op, ct));
        Assert.Equal(SessionOperationStatus.InvalidState, openFromOff.Status);
        Assert.Empty(agentOff.Commands);
        Assert.Empty(agentOff.Sessions);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Sessions.AsNoTracking().CountAsync(s => s.StationId == enrolledOff.StationId, ct)));
        Assert.Equal(0, await factory.WithDbAsync(db => db.Commands.AsNoTracking().CountAsync(c => c.StationId == enrolledOff.StationId, ct)));
        Assert.Equal(0, await factory.WithDbAsync(db => db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == enrolledOff.StationId, ct)));

        // 2. Postazione 2 Online e Ready ma senza tariffa -> NoRateConfigured, nessun comando/sessione/SessionUpdated.
        var (stationNoRate, agentNoRate) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _2 = agentNoRate;
        await factory.WithDbAsync(db => db.StationRates.Where(r => r.StationId == stationNoRate).ExecuteDeleteAsync(ct));

        var stateEventsBefore = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == stationNoRate, ct));

        var openNoRate = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationNoRate, op, ct));
        Assert.Equal(SessionOperationStatus.NoRateConfigured, openNoRate.Status);
        Assert.Empty(agentNoRate.Commands);
        Assert.Empty(agentNoRate.Sessions);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Sessions.AsNoTracking().CountAsync(s => s.StationId == stationNoRate, ct)));
        Assert.Equal(0, await factory.WithDbAsync(db => db.Commands.AsNoTracking().CountAsync(c => c.StationId == stationNoRate, ct)));
        Assert.Equal(stateEventsBefore, await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == stationNoRate, ct)));

        // 3. Postazione 3 Offline in Ready -> StationOffline, nessun comando/sessione.
        var enrolledOffline = await FakeAgent.EnrollAsync(factory, 3, "AA-BB-CC-DD-EE-03");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolledOffline.StationId, ct);
        var stateEventsOfflineBefore = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == enrolledOffline.StationId, ct));

        var openOffline = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(enrolledOffline.StationId, op, ct));
        Assert.Equal(SessionOperationStatus.StationOffline, openOffline.Status);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Sessions.AsNoTracking().CountAsync(s => s.StationId == enrolledOffline.StationId, ct)));
        Assert.Equal(0, await factory.WithDbAsync(db => db.Commands.AsNoTracking().CountAsync(c => c.StationId == enrolledOffline.StationId, ct)));
        Assert.Equal(stateEventsOfflineBefore, await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == enrolledOffline.StationId, ct)));
    }

    [Fact]
    [Trait("Req", "CV-03")]
    [Trait("Req", "D-08")]
    public async Task AccessRequestEdgeCases_DuplicatePendingSkewedClockAndTerminalStates()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var stationId = enrolled.StationId;
        await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        await using var _ = agent;

        // 1. Richiesta con occurredAt sfasato di 2 min nel passato -> ExpiresAt usa l'ora del server (T0 + 300s).
        var pastOccurredAt = SessionTestHelpers.T0.AddMinutes(-2);
        var req1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.CreateAccessRequestAsync(stationId, pastOccurredAt, ct));
        Assert.True(req1.IsOk);
        var req1Id = req1.AccessRequestId!.Value;

        var req1Row = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == req1Id, ct));
        Assert.Equal(pastOccurredAt, req1Row.RequestedAt);
        Assert.Equal(SessionTestHelpers.T0.AddSeconds(300), req1Row.ExpiresAt);

        // 2. Seconda CreateAccessRequestAsync con richiesta gia' Pending -> InvalidState, una sola riga.
        var duplicateCreate = await SessionTestHelpers.WithSessionsAsync(factory, s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0, ct));
        Assert.Equal(SessionOperationStatus.InvalidState, duplicateCreate.Status);
        Assert.Equal(1, await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking().CountAsync(r => r.StationId == stationId, ct)));

        // 3. Rifiuto -> comando DenyAccess(Rejected) marcato Delivered; seconda Reject o Accept -> InvalidState.
        var rejected = await SessionTestHelpers.WithSessionsAsync(factory, s => s.RejectAccessRequestAsync(req1Id, op, ct));
        Assert.True(rejected.IsOk);
        Assert.NotNull(rejected.CommandId);
        await WaitForCommandAsync(agent, CommandType.DenyAccess);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, rejected.CommandId.Value, ct));

        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.AcceptAccessRequestAsync(req1Id, op, ct))).Status);
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.RejectAccessRequestAsync(req1Id, op, ct))).Status);

        // 4. Nuova richiesta annullata dal cliente -> Accept e Reject restituiscono InvalidState.
        var req2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0.AddMinutes(1), ct));
        Assert.True(req2.IsOk);
        var req2Id = req2.AccessRequestId!.Value;
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.CancelAccessRequestAsync(stationId, SessionTestHelpers.T0.AddMinutes(1), ct))).IsOk);

        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.AcceptAccessRequestAsync(req2Id, op, ct))).Status);
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.RejectAccessRequestAsync(req2Id, op, ct))).Status);

        // 5. Nuova richiesta scaduta -> Reject restituisce Expired, Accept restituisce Expired.
        var req3 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.CreateAccessRequestAsync(stationId, time.GetUtcNow(), ct));
        Assert.True(req3.IsOk);
        var req3Id = req3.AccessRequestId!.Value;
        time.Advance(TimeSpan.FromSeconds(301));
        await SessionTestHelpers.WithSessionsAsync(factory, s => s.ExpireAccessRequestsAsync(ct));
        await WaitForCommandAsync(agent, CommandType.DenyAccess);

        Assert.Equal(
            SessionOperationStatus.Expired,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.RejectAccessRequestAsync(req3Id, op, ct))).Status);
        Assert.Equal(
            SessionOperationStatus.Expired,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.AcceptAccessRequestAsync(req3Id, op, ct))).Status);

        // 6. Nuova richiesta accettata -> comando GrantAccess Delivered; Accept e Reject successivi -> InvalidState.
        var req4 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.CreateAccessRequestAsync(stationId, time.GetUtcNow(), ct));
        Assert.True(req4.IsOk);
        var req4Id = req4.AccessRequestId!.Value;

        var accepted = await SessionTestHelpers.WithSessionsAsync(factory, s => s.AcceptAccessRequestAsync(req4Id, op, ct));
        Assert.True(accepted.IsOk);
        Assert.NotNull(accepted.CommandId);
        await WaitForCommandAsync(agent, CommandType.GrantAccess);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, accepted.CommandId.Value, ct));

        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.AcceptAccessRequestAsync(req4Id, op, ct))).Status);
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.RejectAccessRequestAsync(req4Id, op, ct))).Status);
    }

    [Fact]
    [Trait("Req", "D-19")]
    [Trait("Req", "PN-07")]
    [Trait("Req", "CV-01")]
    public async Task SettleBillAndMarkPaid_GuardInvalidStatesAndDeliverBeginCleanupOnReconnect()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var stationId = enrolled.StationId;
        await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;
        await WaitForCommandAsync(agent, CommandType.OpenSession);
        await WaitForSessionViewAsync(agent);

        // SettleBillAsync e MarkPaidAsync su sessione ancora Open -> InvalidState, nessun comando, stato invariato.
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: true, op, ct))).Status);
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.MarkPaidAsync(sessionId, op, ct))).Status);
        Assert.Empty(agent.Commands);
        Assert.Empty(agent.Sessions);
        Assert.Equal(StationState.SessionOpen, await GetStationStateAsync(factory, stationId, ct));

        // Chiusura sessione -> stato Closing.
        time.Advance(TimeSpan.FromMinutes(30));
        var ended = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct));
        Assert.True(ended.IsOk);
        await WaitForCommandAsync(agent, CommandType.EndSession);
        await WaitForSessionViewAsync(agent);

        // Scollega l'agente, poi SettleBillAsync(paid: false) -> BeginCleanup resta Pending e viene consegnato al Hello (Q28).
        await agent.DisposeAsync();
        await TimerTimeProvider.WaitUntilAsync(() =>
            factory.Services.GetRequiredService<StationPresenceTracker>().Get(stationId).Connectivity == ConnectivityState.Offline,
            "postazione offline prima di SettleBill");

        var settle1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: false, op, ct));
        Assert.True(settle1.IsOk);
        Assert.NotNull(settle1.CommandId);
        Assert.Equal(StationState.Cleaning, await GetStationStateAsync(factory, stationId, ct));
        Assert.Equal(CommandStatus.Pending, await GetCommandStatusAsync(factory, settle1.CommandId.Value, ct));

        // Seconda chiamata a SettleBillAsync sulla stessa sessione (stato ora Cleaning) -> InvalidState, un solo BeginCleanup.
        var settle2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: true, op, ct));
        Assert.Equal(SessionOperationStatus.InvalidState, settle2.Status);
        var cleanupCount = await factory.WithDbAsync(db =>
            db.Commands.AsNoTracking().CountAsync(c => c.StationId == stationId && c.Type == CommandType.BeginCleanup, ct));
        Assert.Equal(1, cleanupCount);

        // Riconnessione agente con lo stesso token entro 10 minuti -> Hello consegna BeginCleanup e lo marca Delivered (Q28).
        time.Advance(TimeSpan.FromMinutes(5));
        await using var reconnected = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var hello = await reconnected.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        var pendingCleanup = Assert.Single(hello.PendingCommands, c => c.Type == CommandType.BeginCleanup);
        Assert.Equal(settle1.CommandId.Value, pendingCleanup.CommandId);
        Assert.Equal(CommandStatus.Delivered, await GetCommandStatusAsync(factory, settle1.CommandId.Value, ct));

        // MarkPaidAsync -> Paid senza toccare CurrentState ne' creare StationStateEvent; seconda chiamata -> InvalidState.
        var stateBeforeMarkPaid = await GetStationStateAsync(factory, stationId, ct);
        var stateEventsBefore = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == stationId, ct));
        var commandsBefore = await factory.WithDbAsync(db =>
            db.Commands.AsNoTracking().CountAsync(c => c.StationId == stationId, ct));

        var marked = await SessionTestHelpers.WithSessionsAsync(factory, s => s.MarkPaidAsync(sessionId, op, ct));
        Assert.True(marked.IsOk);
        Assert.Equal(stateBeforeMarkPaid, await GetStationStateAsync(factory, stationId, ct));
        Assert.Equal(stateEventsBefore, await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == stationId, ct)));
        Assert.Equal(commandsBefore, await factory.WithDbAsync(db =>
            db.Commands.AsNoTracking().CountAsync(c => c.StationId == stationId, ct)));

        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(factory, s => s.MarkPaidAsync(sessionId, op, ct))).Status);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-04")]
    public async Task RecordGameEvents_RejectClosedOrMissingSession_AndDeduplicateEventIdAndSequence()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var stationId = enrolled.StationId;
        await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        await using var _ = agent;

        // Sessione inesistente -> NotFound.
        var missingId = Guid.CreateVersion7(SessionTestHelpers.T0);
        Assert.Equal(
            SessionOperationStatus.NotFound,
            (await SessionTestHelpers.WithSessionsAsync(
                factory,
                s => s.RecordGameStartedAsync(missingId, Guid.CreateVersion7(SessionTestHelpers.T0), SessionTestHelpers.T0, 1, SessionTestHelpers.Game(missingId), ct))).Status);
        Assert.Equal(
            SessionOperationStatus.NotFound,
            (await SessionTestHelpers.WithSessionsAsync(
                factory,
                s => s.RecordGameStoppedAsync(missingId, Guid.CreateVersion7(SessionTestHelpers.T0), SessionTestHelpers.T0, 2, SessionTestHelpers.Game(missingId), ct))).Status);

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;
        await WaitForSessionViewAsync(agent);

        // EventId vuoto o SessionId incoerente nel payload -> InvalidState.
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(
                factory,
                s => s.RecordGameStartedAsync(sessionId, Guid.Empty, SessionTestHelpers.T0, 1, SessionTestHelpers.Game(sessionId), ct))).Status);
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(
                factory,
                s => s.RecordGameStartedAsync(sessionId, Guid.CreateVersion7(SessionTestHelpers.T0), SessionTestHelpers.T0, 1, SessionTestHelpers.Game(missingId), ct))).Status);

        // FirstGameStarted (seq 1) + duplicato stesso sequence con EventId diverso -> idempotente, 1 sola riga.
        var startEventId = Guid.CreateVersion7(SessionTestHelpers.T0);
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(sessionId, startEventId, SessionTestHelpers.T0, 1, SessionTestHelpers.Game(sessionId, "game.exe"), ct))).IsOk);
        await WaitForSessionViewAsync(agent);

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(sessionId, Guid.CreateVersion7(SessionTestHelpers.T0.AddSeconds(1)), SessionTestHelpers.T0, 1, SessionTestHelpers.Game(sessionId, "game.exe"), ct))).IsOk);
        Assert.Empty(agent.Sessions);

        // GameStopped (seq 2) + duplicato stesso EventId -> idempotente, 1 sola riga, nessun secondo SessionUpdated.
        var stopEventId = Guid.CreateVersion7(SessionTestHelpers.T0.AddMinutes(5));
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStoppedAsync(sessionId, stopEventId, time.GetUtcNow(), 2, SessionTestHelpers.Game(sessionId, "game.exe"), ct))).IsOk);
        await WaitForSessionViewAsync(agent);

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStoppedAsync(sessionId, stopEventId, time.GetUtcNow(), 2, SessionTestHelpers.Game(sessionId, "game.exe"), ct))).IsOk);
        Assert.Empty(agent.Sessions);

        var eventsBeforeClose = await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking().Where(e => e.SessionId == sessionId).ToListAsync(ct));
        Assert.Single(eventsBeforeClose, e => e.Type == SessionEventType.FirstGameStarted);
        Assert.Single(eventsBeforeClose, e => e.Type == SessionEventType.GameStopped);

        // Chiusura sessione -> RecordGameStartedAsync e RecordGameStoppedAsync restituiscono InvalidState.
        time.Advance(TimeSpan.FromMinutes(25));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);
        await WaitForSessionViewAsync(agent);

        var countAfterClose = await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking().CountAsync(e => e.SessionId == sessionId, ct));

        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(
                factory,
                s => s.RecordGameStartedAsync(sessionId, Guid.CreateVersion7(time.GetUtcNow()), time.GetUtcNow(), 3, SessionTestHelpers.Game(sessionId), ct))).Status);
        Assert.Equal(
            SessionOperationStatus.InvalidState,
            (await SessionTestHelpers.WithSessionsAsync(
                factory,
                s => s.RecordGameStoppedAsync(sessionId, Guid.CreateVersion7(time.GetUtcNow()), time.GetUtcNow(), 4, SessionTestHelpers.Game(sessionId), ct))).Status);

        Assert.Equal(countAfterClose, await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking().CountAsync(e => e.SessionId == sessionId, ct)));
        Assert.Empty(agent.Sessions);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "TR-06")]
    [Trait("Req", "PN-06")]
    [Trait("Req", "PN-09")]
    public async Task SessionBilling_DeserializesGapDetectedGapResolvedAndAdjustedFromDatabase()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        var op = Actor.Operator(opId);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var stationId = enrolled.StationId;
        await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        // Salva un GapDetected di 15 minuti [T0+10m, T0+25m) nel database.
        var gapEventId = Guid.CreateVersion7(SessionTestHelpers.T0.AddMinutes(25));
        await factory.WithDbAsync(async db =>
        {
            db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = gapEventId,
                SessionId = sessionId,
                StationId = stationId,
                Type = SessionEventType.GapDetected,
                OccurredAt = SessionTestHelpers.T0.AddMinutes(25),
                Source = SessionEventSource.Server,
                PayloadJson = JsonDefaults.Serialize(new GapDetectedData(
                    SessionTestHelpers.T0.AddMinutes(10),
                    SessionTestHelpers.T0.AddMinutes(25))),
                RecordedAt = SessionTestHelpers.T0.AddMinutes(25),
            });
            await db.SaveChangesAsync(ct);
            return 0;
        });

        // Chiusura a T0+60m: di default il buco non risolto si fattura -> 300 c, UnresolvedGaps = 1, IsOverridden = false.
        time.Advance(TimeSpan.FromMinutes(60));
        var ended = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.Equal(300L, ended.Bill!.AmountCents);
        Assert.Equal(1, ended.Bill.UnresolvedGaps);
        Assert.False(ended.Bill.IsOverridden);

        // Risoluzione del buco come NON fatturabile -> UnresolvedGaps = 0, EffectiveSeconds = 2700 (45 min), AmountCents = 225.
        time.Advance(TimeSpan.FromMinutes(1));
        var resolvedAt = time.GetUtcNow();
        await factory.WithDbAsync(async db =>
        {
            db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(resolvedAt),
                SessionId = sessionId,
                StationId = stationId,
                Type = SessionEventType.GapResolved,
                OccurredAt = resolvedAt,
                Source = SessionEventSource.Server,
                ActorId = opId,
                PayloadJson = JsonDefaults.Serialize(new GapResolvedData(gapEventId, Billable: false)),
                RecordedAt = resolvedAt,
            });
            await db.SaveChangesAsync(ct);
            return 0;
        });

        var billAfterGapResolved = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(billAfterGapResolved);
        Assert.Equal(0, billAfterGapResolved.UnresolvedGaps);
        Assert.False(billAfterGapResolved.IsOverridden);
        Assert.Equal(2700L, billAfterGapResolved.EffectiveSeconds);
        Assert.Equal(225L, billAfterGapResolved.AmountCents);

        // Correzione manuale con override importo -> IsOverridden = true, AmountCents = 180.
        time.Advance(TimeSpan.FromMinutes(1));
        var adjustedAt = time.GetUtcNow();
        await factory.WithDbAsync(async db =>
        {
            db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(adjustedAt),
                SessionId = sessionId,
                StationId = stationId,
                Type = SessionEventType.Adjusted,
                OccurredAt = adjustedAt,
                Source = SessionEventSource.Server,
                ActorId = opId,
                PayloadJson = JsonDefaults.Serialize(new AdjustedData("Sconto gestore", null, null, 180L)),
                RecordedAt = adjustedAt,
            });
            await db.SaveChangesAsync(ct);
            return 0;
        });

        var billAfterAdjusted = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(billAfterAdjusted);
        Assert.Equal(0, billAfterAdjusted.UnresolvedGaps);
        Assert.True(billAfterAdjusted.IsOverridden);
        Assert.Equal(180L, billAfterAdjusted.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    [Trait("Req", "TR-02")]
    public async Task EndSessionWhilePaused_ExcludesOpenPauseInterval()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var stationId = enrolled.StationId;
        await SessionTestHelpers.BringStationToReadyAsync(factory, stationId, ct);
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        var sessionId = opened.SessionId!.Value;
        await WaitForSessionViewAsync(agent);

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(sessionId, Guid.CreateVersion7(SessionTestHelpers.T0), SessionTestHelpers.T0, 1, SessionTestHelpers.Game(sessionId), ct))).IsOk);
        await WaitForSessionViewAsync(agent);

        // 40 min di gioco, poi pausa di 20 min, poi chiusura diretta senza ripresa -> 40 min effettivi = 200 c.
        time.Advance(TimeSpan.FromMinutes(40));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct))).IsOk);
        await WaitForSessionViewAsync(agent);

        time.Advance(TimeSpan.FromMinutes(20));
        var ended = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.Equal(200L, ended.Bill!.AmountCents);
        Assert.Equal(2400L, ended.Bill.EffectiveSeconds);
        Assert.Equal(1200L, ended.Bill.PausedSeconds);

        var finalView = await WaitForSessionViewAsync(agent);
        Assert.Equal(SessionStatusView.Closed, finalView.Status);
        Assert.False(finalView.IsPaused);
        Assert.Equal(200L, finalView.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "D-08")]
    public async Task ExternalTransactionRollback_OnOpenSession_SendsNoCommandAndNoSessionUpdated()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();

            await using var outerTx = await db.Database.BeginTransactionAsync(ct);
            var opened = await sessions.OpenSessionAsync(stationId, op, ct);
            Assert.True(opened.IsOk);
            await outerTx.RollbackAsync(ct);
        }

        Assert.Empty(agent.Commands);
        Assert.Empty(agent.Sessions);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, stationId, ct));
        Assert.Equal(0, await factory.WithDbAsync(db => db.Sessions.AsNoTracking().CountAsync(s => s.StationId == stationId, ct)));
        Assert.Equal(0, await factory.WithDbAsync(db => db.Commands.AsNoTracking().CountAsync(c => c.StationId == stationId, ct)));
    }

    private static async Task<CommandEnvelope> WaitForCommandAsync(FakeAgent agent, CommandType expectedType)
    {
        await TimerTimeProvider.WaitUntilAsync(() => !agent.Commands.IsEmpty, $"comando {expectedType}");
        Assert.True(agent.Commands.TryDequeue(out var envelope));
        Assert.Equal(expectedType, envelope.Type);
        return envelope;
    }

    private static async Task<SessionView> WaitForSessionViewAsync(FakeAgent agent)
    {
        await TimerTimeProvider.WaitUntilAsync(() => !agent.Sessions.IsEmpty, "notifica SessionUpdated");
        Assert.True(agent.Sessions.TryDequeue(out var view));
        return view;
    }

    private static Task<CommandStatus> GetCommandStatusAsync(
        UnderdomeServerFactory factory,
        Guid commandId,
        CancellationToken ct) =>
        factory.WithDbAsync(db =>
            db.Commands.AsNoTracking()
                .Where(c => c.Id == commandId)
                .Select(c => c.Status)
                .SingleAsync(ct));

    private static Task<StationState> GetStationStateAsync(
        UnderdomeServerFactory factory,
        Guid stationId,
        CancellationToken ct) =>
        factory.WithDbAsync(db =>
            db.Stations.AsNoTracking()
                .Where(s => s.Id == stationId)
                .Select(s => s.CurrentState)
                .SingleAsync(ct));
}
