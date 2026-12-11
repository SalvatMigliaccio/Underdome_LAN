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

namespace Underdome.Server.Tests.Sessions;

// Req: TR-05, D-19, PN-07, CV-01, NF-06, TR-04 - pause/ripresa (e errori doppia pausa/ripresa senza pausa),
// chiusura cliente/gestore, chiusura conto pagato/da pagare + BeginCleanup, MarkPaid senza cambio stato,
// tracciabilita' completa AuditEntries + StationStateEvents, transazioni esterne (piano 012, criteri 5, 9, 10).
public sealed class SessionLifecycleTests
{
    [Fact]
    [Trait("Req", "TR-05")]
    [Trait("Req", "NF-06")]
    public async Task PauseAndResume_ExcludeInterval_AndRejectDoublePauseOrUnpausedResume()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        var op = Actor.Operator(opId);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        Assert.True(opened.IsOk);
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

        // Resume senza pausa -> NotPaused.
        var resumeWithoutPause = await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct));
        Assert.Equal(SessionOperationStatus.NotPaused, resumeWithoutPause.Status);

        // Pausa a T0+20m.
        time.Advance(TimeSpan.FromMinutes(20));
        var paused = await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct));
        Assert.True(paused.IsOk);

        // Doppia pausa -> AlreadyPaused.
        var doublePause = await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct));
        Assert.Equal(SessionOperationStatus.AlreadyPaused, doublePause.Status);

        var openWhilePaused = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetOpenSessionAsync(stationId, ct));
        Assert.NotNull(openWhilePaused);
        Assert.True(openWhilePaused.IsPaused);

        // Ripresa a T0+35m (15 min di pausa).
        time.Advance(TimeSpan.FromMinutes(15));
        var resumed = await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct));
        Assert.True(resumed.IsOk);

        // Seconda ripresa senza pausa -> NotPaused.
        var secondResume = await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct));
        Assert.Equal(SessionOperationStatus.NotPaused, secondResume.Status);

        // Chiusura a T0+60m -> 45 min effettivi a 300 c/h = 225 c.
        time.Advance(TimeSpan.FromMinutes(25));
        var ended = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct));
        Assert.True(ended.IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(225L, bill.AmountCents);
        Assert.Equal(2700L, bill.EffectiveSeconds);
        Assert.Equal(900L, bill.PausedSeconds);

        await TimerTimeProvider.WaitUntilAsync(() => agent.Commands.Count >= 4, "ricezione comandi Open/Pause/Resume/End");
        var commandTypes = agent.Commands.Select(c => c.Type).ToList();
        Assert.Contains(CommandType.PauseSession, commandTypes);
        Assert.Contains(CommandType.ResumeSession, commandTypes);
    }

    [Fact]
    [Trait("Req", "TR-05")]
    [Trait("Req", "D-08")]
    public async Task PauseAndResume_AllowedWhenStationIsOffline()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        await agent.DisposeAsync();
        await TimerTimeProvider.WaitUntilAsync(() =>
            factory.Services.GetRequiredService<StationPresenceTracker>().Get(stationId).Connectivity == ConnectivityState.Offline,
            "postazione offline");

        var paused = await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct));
        Assert.True(paused.IsOk);

        var pauseCmdBeforeExpiry = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == paused.CommandId!.Value, ct));
        Assert.Equal(CommandStatus.Pending, pauseCmdBeforeExpiry.Status);

        // Dopo la scadenza del comando (30 s), il comando offline passa a Expired (piano 012, par. 8);
        // la ripresa resta ammessa anche offline.
        time.Advance(TimeSpan.FromMinutes(5));
        await TimerTimeProvider.WaitUntilAsync(() =>
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            return db.Commands.AsNoTracking().Any(c => c.Id == paused.CommandId!.Value && c.Status == CommandStatus.Expired);
        }, "scadenza comando PauseSession offline");

        var resumed = await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct));
        Assert.True(resumed.IsOk);

        var resumeCmd = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == resumed.CommandId!.Value, ct));
        Assert.Equal(CommandStatus.Pending, resumeCmd.Status);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "CV-01")]
    public async Task EndSessionByClient_RecordsCloseRequestedAndClosedAtOccurredAt()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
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

        var clientClosedAt = SessionTestHelpers.T0.AddMinutes(40);
        time.Advance(TimeSpan.FromMinutes(42));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Client(stationId), occurredAt: clientClosedAt, cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.Equal(200L, ended.Bill!.AmountCents);
        Assert.Equal(clientClosedAt, ended.Bill.ClosedAt);

        var events = await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking().Where(e => e.SessionId == sessionId).ToListAsync(ct));
        var closeReq = Assert.Single(events, e => e.Type == SessionEventType.CloseRequested);
        var closed = Assert.Single(events, e => e.Type == SessionEventType.Closed);
        Assert.Equal(clientClosedAt, closeReq.OccurredAt);
        Assert.Equal(clientClosedAt, closed.OccurredAt);
    }

    [Fact]
    [Trait("Req", "D-19")]
    [Trait("Req", "PN-07")]
    [Trait("Req", "NF-06")]
    public async Task SettleBill_PaidOrUnpaid_MovesToCleaningWithBeginCleanup_AndMarkPaidDoesNotChangeState()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        var op = Actor.Operator(opId);

        // Sessione 1 (postazione 1): conto chiuso "da pagare dopo", poi pagato in seguito con MarkPaidAsync.
        var (station1, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _1 = agent1;

        var open1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station1, op, ct));
        var session1Id = open1.SessionId!.Value;
        time.Advance(TimeSpan.FromMinutes(30));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(session1Id, op, cancellationToken: ct))).IsOk);

        var settledUnpaid = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.SettleBillAsync(session1Id, paid: false, op, ct));
        Assert.True(settledUnpaid.IsOk);

        await TimerTimeProvider.WaitUntilAsync(
            () => agent1.Commands.Any(c => c.Type == CommandType.BeginCleanup),
            "ricezione BeginCleanup postazione 1");
        var cleanupCmd1 = agent1.Commands.Single(c => c.Type == CommandType.BeginCleanup);
        Assert.Equal(session1Id, Assert.IsType<SessionPayload>(cleanupCmd1.Payload).SessionId);

        var st1State = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == station1).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Cleaning, st1State);

        var s1Row = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session1Id, ct));
        Assert.Equal(PaymentStatus.Unpaid, s1Row.PaymentStatus);
        Assert.Null(s1Row.PaidAt);
        Assert.Null(s1Row.PaidBy);

        var stateEventsBeforeMarkPaid = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == station1, ct));

        time.Advance(TimeSpan.FromMinutes(15));
        var paidLaterAt = time.GetUtcNow();
        var markedPaid = await SessionTestHelpers.WithSessionsAsync(factory, s => s.MarkPaidAsync(session1Id, op, ct));
        Assert.True(markedPaid.IsOk);

        var s1Paid = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session1Id, ct));
        Assert.Equal(PaymentStatus.Paid, s1Paid.PaymentStatus);
        Assert.Equal(paidLaterAt, s1Paid.PaidAt);
        Assert.Equal(opId, s1Paid.PaidBy);

        var stateEventsAfterMarkPaid = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().CountAsync(e => e.StationId == station1, ct));
        Assert.Equal(stateEventsBeforeMarkPaid, stateEventsAfterMarkPaid);

        // Seconda chiamata a MarkPaidAsync sulla stessa sessione -> InvalidState.
        var markPaidAgain = await SessionTestHelpers.WithSessionsAsync(factory, s => s.MarkPaidAsync(session1Id, op, ct));
        Assert.Equal(SessionOperationStatus.InvalidState, markPaidAgain.Status);

        // Sessione 2 (postazione 2): conto chiuso "pagato" subito.
        var (station2, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _2 = agent2;

        var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station2, op, ct));
        var session2Id = open2.SessionId!.Value;
        time.Advance(TimeSpan.FromMinutes(30));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(session2Id, op, cancellationToken: ct))).IsOk);

        var settledPaidAt = time.GetUtcNow();
        var settledPaid = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.SettleBillAsync(session2Id, paid: true, op, ct));
        Assert.True(settledPaid.IsOk);

        await TimerTimeProvider.WaitUntilAsync(
            () => agent2.Commands.Any(c => c.Type == CommandType.BeginCleanup),
            "ricezione BeginCleanup postazione 2");

        var st2State = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == station2).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Cleaning, st2State);

        var s2Row = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session2Id, ct));
        Assert.Equal(PaymentStatus.Paid, s2Row.PaymentStatus);
        Assert.Equal(settledPaidAt, s2Row.PaidAt);
        Assert.Equal(opId, s2Row.PaidBy);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task FullLifecycle_WritesAuditEntriesAndStationStateEventsWithActors()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        var op = Actor.Operator(opId);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // 1. Richiesta -> accettazione -> primo gioco -> pausa -> ripresa -> chiusura -> conto da pagare -> pagato.
        var req = await SessionTestHelpers.WithSessionsAsync(factory, s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0, ct));
        var accepted = await SessionTestHelpers.WithSessionsAsync(factory, s => s.AcceptAccessRequestAsync(req.AccessRequestId!.Value, op, ct));
        var sessionId = accepted.SessionId!.Value;

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.PauseAsync(sessionId, op, ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.ResumeAsync(sessionId, op, ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(25));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, op, cancellationToken: ct))).IsOk);
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: false, op, ct))).IsOk);
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.MarkPaidAsync(sessionId, op, ct))).IsOk);

        var audits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().ToListAsync(ct));

        Assert.Contains(audits, a => a.Action == AuditActions.AccessRequestCreated && a.ActorType == ActorType.Client && a.ActorId == stationId);
        Assert.Contains(audits, a => a.Action == AuditActions.AccessRequestAccepted && a.ActorType == ActorType.Operator && a.ActorId == opId);
        Assert.Contains(audits, a => a.Action == AuditActions.SessionFirstGameStarted && a.ActorType == ActorType.Agent && a.ActorId == stationId);
        Assert.Contains(audits, a => a.Action == AuditActions.SessionPaused && a.ActorType == ActorType.Operator && a.ActorId == opId);
        Assert.Contains(audits, a => a.Action == AuditActions.SessionResumed && a.ActorType == ActorType.Operator && a.ActorId == opId);
        Assert.Contains(audits, a => a.Action == AuditActions.SessionEnded && a.ActorType == ActorType.Operator && a.ActorId == opId);
        Assert.Contains(audits, a => a.Action == AuditActions.BillSettled && a.ActorType == ActorType.Operator && a.ActorId == opId);
        Assert.Contains(audits, a => a.Action == AuditActions.SessionMarkedPaid && a.ActorType == ActorType.Operator && a.ActorId == opId);

        var stateEvents = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking().Where(e => e.StationId == stationId).ToListAsync(ct));

        Assert.Contains(stateEvents, e => e.Trigger == StationTrigger.AccessRequested && e.ActorType == ActorType.Client && e.ActorId == stationId);
        Assert.Contains(stateEvents, e => e.Trigger == StationTrigger.AccessAccepted && e.ActorType == ActorType.Operator && e.ActorId == opId);
        Assert.Contains(stateEvents, e => e.Trigger == StationTrigger.FirstGameStarted && e.ActorType == ActorType.Agent && e.ActorId == stationId);
        Assert.Contains(stateEvents, e => e.Trigger == StationTrigger.SessionEnded && e.ActorType == ActorType.Operator && e.ActorId == opId);
        Assert.Contains(stateEvents, e => e.Trigger == StationTrigger.BillSettled && e.ActorType == ActorType.Operator && e.ActorId == opId);

        // Paused e Resumed non creano StationStateEvent (piano 011 par. 5.1).
        Assert.DoesNotContain(stateEvents, e => e.Trigger is StationTrigger.Paused or StationTrigger.Resumed);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task ExternalTransactionRollback_RevertsSessionChangesAndDispatchesNothing()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var op = Actor.Operator(Guid.CreateVersion7(SessionTestHelpers.T0));

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, op, ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        await TimerTimeProvider.WaitUntilAsync(() => !agent.Sessions.IsEmpty, "primo SessionUpdated");
        while (agent.Sessions.TryDequeue(out var discarded))
        {
            Assert.NotNull(discarded);
        }

        // Partecipazione a una transazione esterna poi annullata (scenario piano 013): nulla salvato, nulla inviato.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();

            await using var outerTx = await db.Database.BeginTransactionAsync(ct);
            var res = await sessions.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct);
            Assert.True(res.IsOk);
            await outerTx.RollbackAsync(ct);
        }

        var state = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.SessionOpen, state);

        var gameEvents = await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking()
                .CountAsync(e => e.SessionId == sessionId && e.Type == SessionEventType.FirstGameStarted, ct));
        Assert.Equal(0, gameEvents);
        Assert.True(agent.Sessions.IsEmpty);
    }
}
