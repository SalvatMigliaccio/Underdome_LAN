using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Sessions;

// Req: CV-03, D-08, PN-02, CV-01, NF-06 - creazione, scadenza, accettazione, rifiuto, annullamento,
// postazione offline per apertura/accettazione vs chiusura (piano 012, criteri 6-8).
public sealed class AccessRequestTests
{
    [Fact]
    [Trait("Req", "CV-03")]
    [Trait("Req", "NF-06")]
    public async Task UnhandledAccessRequest_ExpiresAfterTimeout_SendsDenyExpired_AndRejectsLaterAccept()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // L'agente invia un occurredAt spostato indietro di 2 minuti: ExpiresAt deve usare l'ora del SERVER (T0 + 300s).
        var agentOccurredAt = SessionTestHelpers.T0.AddMinutes(-2);
        var created = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(stationId, agentOccurredAt, ct));
        Assert.True(created.IsOk);
        var requestId = created.AccessRequestId!.Value;

        var row = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == requestId, ct));
        Assert.Equal(AccessRequestStatus.Pending, row.Status);
        Assert.Equal(agentOccurredAt, row.RequestedAt);
        Assert.Equal(SessionTestHelpers.T0.AddSeconds(300), row.ExpiresAt);

        // Avanza di 301 s -> ExpireAccessRequestsAsync fa scadere la richiesta (anche prima o durante lo sweep).
        time.Advance(TimeSpan.FromSeconds(301));
        await SessionTestHelpers.WithSessionsAsync(factory, s => s.ExpireAccessRequestsAsync(ct));

        await TimerTimeProvider.WaitUntilAsync(() => !agent.Commands.IsEmpty, "ricezione DenyAccess(Expired)");
        Assert.True(agent.Commands.TryDequeue(out var envelope));
        Assert.Equal(CommandType.DenyAccess, envelope.Type);
        var payload = Assert.IsType<DenyAccessPayload>(envelope.Payload);
        Assert.Equal(requestId, payload.AccessRequestId);
        Assert.Equal(AccessDenialReason.Expired, payload.Reason);

        var expiredRow = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == requestId, ct));
        Assert.Equal(AccessRequestStatus.Expired, expiredRow.Status);

        var state = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Ready, state);

        // Una richiesta scaduta non si puo' accettare -> Expired.
        var acceptAfterExpiry = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.AcceptAccessRequestAsync(requestId, Actor.Operator(opId), ct));
        Assert.Equal(SessionOperationStatus.Expired, acceptAfterExpiry.Status);
    }

    [Fact]
    [Trait("Req", "CV-03")]
    public async Task BackgroundExpiryService_ExpiresPendingRequestAutomatically()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _ = agent;

        var created = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0, ct));
        Assert.True(created.IsOk);
        var requestId = created.AccessRequestId!.Value;

        // Avanza oltre 300 s + intervallo di controllo (5 s): AccessRequestExpiryService fa scadere da solo.
        time.Advance(TimeSpan.FromSeconds(306));

        await TimerTimeProvider.WaitUntilAsync(() =>
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            return db.AccessRequests.AsNoTracking().Any(r => r.Id == requestId && r.Status == AccessRequestStatus.Expired);
        }, "scadenza automatica richiesta di accesso");

        await TimerTimeProvider.WaitUntilAsync(() => !agent.Commands.IsEmpty, "ricezione DenyAccess(Expired) da background");
        Assert.True(agent.Commands.TryDequeue(out var envelope));
        Assert.Equal(CommandType.DenyAccess, envelope.Type);
        Assert.Equal(AccessDenialReason.Expired, Assert.IsType<DenyAccessPayload>(envelope.Payload).Reason);
    }

    [Fact]
    [Trait("Req", "CV-03")]
    public async Task AcceptRequestPastExpiresAt_BeforeSweepRuns_ReturnsExpired()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>
        {
            // Sweep lungo per verificare il controllo esplicito in AcceptAccessRequestAsync prima dello sweep.
            ["AccessRequests:SweepIntervalSeconds"] = "3600",
        });
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var created = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0, ct));
        Assert.True(created.IsOk);

        time.Advance(TimeSpan.FromSeconds(300));
        var accepted = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.AcceptAccessRequestAsync(created.AccessRequestId!.Value, Actor.Operator(opId), ct));
        Assert.Equal(SessionOperationStatus.Expired, accepted.Status);
    }

    [Fact]
    [Trait("Req", "D-08")]
    [Trait("Req", "PN-02")]
    [Trait("Req", "NF-06")]
    public async Task AcceptAndRejectAccessRequest_UpdateStateAndDeliverCommands()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        // Postazione 1: richiesta -> accettazione -> SessionOpen + GrantAccess con SessionId + SessionUpdated.
        var (station1, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _1 = agent1;

        var req1 = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(station1, SessionTestHelpers.T0, ct));
        Assert.True(req1.IsOk);

        var accepted = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.AcceptAccessRequestAsync(req1.AccessRequestId!.Value, Actor.Operator(opId), ct));
        Assert.True(accepted.IsOk);
        var sessionId = accepted.SessionId!.Value;

        await TimerTimeProvider.WaitUntilAsync(() => !agent1.Commands.IsEmpty, "ricezione GrantAccess");
        Assert.True(agent1.Commands.TryDequeue(out var grantEnvelope));
        Assert.Equal(CommandType.GrantAccess, grantEnvelope.Type);
        var grantPayload = Assert.IsType<GrantAccessPayload>(grantEnvelope.Payload);
        Assert.Equal(req1.AccessRequestId!.Value, grantPayload.AccessRequestId);
        Assert.Equal(sessionId, grantPayload.SessionId);

        await TimerTimeProvider.WaitUntilAsync(() => !agent1.Sessions.IsEmpty, "ricezione SessionUpdated");
        Assert.True(agent1.Sessions.TryDequeue(out var sessionView));
        Assert.Equal(sessionId, sessionView.SessionId);
        Assert.Equal(SessionStatusView.Open, sessionView.Status);

        var station1State = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == station1).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.SessionOpen, station1State);

        var req1Row = await factory.WithDbAsync(db =>
            db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == req1.AccessRequestId.Value, ct));
        Assert.Equal(AccessRequestStatus.Accepted, req1Row.Status);
        Assert.Equal(opId, req1Row.HandledBy);
        Assert.Equal(sessionId, req1Row.SessionId);

        var sessionRow = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(SessionOpenedVia.AccessRequest, sessionRow.OpenedVia);
        Assert.Equal(opId, sessionRow.OpenedBy);

        // Postazione 2: richiesta -> rifiuto -> Ready + DenyAccess(Rejected).
        var (station2, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _2 = agent2;

        var req2 = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(station2, SessionTestHelpers.T0, ct));
        Assert.True(req2.IsOk);

        var rejected = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RejectAccessRequestAsync(req2.AccessRequestId!.Value, Actor.Operator(opId), ct));
        Assert.True(rejected.IsOk);

        await TimerTimeProvider.WaitUntilAsync(() => !agent2.Commands.IsEmpty, "ricezione DenyAccess(Rejected)");
        Assert.True(agent2.Commands.TryDequeue(out var denyEnvelope));
        Assert.Equal(CommandType.DenyAccess, denyEnvelope.Type);
        var denyPayload = Assert.IsType<DenyAccessPayload>(denyEnvelope.Payload);
        Assert.Equal(req2.AccessRequestId!.Value, denyPayload.AccessRequestId);
        Assert.Equal(AccessDenialReason.Rejected, denyPayload.Reason);

        var station2State = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == station2).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Ready, station2State);

        var req2Row = await factory.WithDbAsync(db =>
            db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == req2.AccessRequestId.Value, ct));
        Assert.Equal(AccessRequestStatus.Rejected, req2Row.Status);
        Assert.Equal(opId, req2Row.HandledBy);
    }

    [Fact]
    [Trait("Req", "CV-03")]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task CancelAccessRequest_ReturnsStationToReadyAndAudits()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var req = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0, ct));
        Assert.True(req.IsOk);

        var cancelledAt = SessionTestHelpers.T0.AddSeconds(15);
        time.Advance(TimeSpan.FromSeconds(15));
        var cancelled = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CancelAccessRequestAsync(stationId, cancelledAt, ct));
        Assert.True(cancelled.IsOk);
        Assert.Equal(req.AccessRequestId, cancelled.AccessRequestId);

        var row = await factory.WithDbAsync(db =>
            db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == req.AccessRequestId!.Value, ct));
        Assert.Equal(AccessRequestStatus.Cancelled, row.Status);
        Assert.Equal(cancelledAt, row.HandledAt);

        var state = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Ready, state);

        var audit = await factory.WithDbAsync(db =>
            db.AuditEntries.AsNoTracking()
                .SingleAsync(a => a.Action == AuditActions.AccessRequestCancelled && a.TargetId == row.Id.ToString(), ct));
        Assert.Equal(ActorType.Client, audit.ActorType);
        Assert.Equal(stationId, audit.ActorId);
    }

    [Fact]
    [Trait("Req", "D-08")]
    public async Task OfflineStation_BlocksOpenAndAccept_ButAllowsEndSessionWithPendingCommand()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        // Postazione 1: offline in Ready -> OpenSessionAsync restituisce StationOffline.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled1.StationId, ct);

        var openOffline = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(enrolled1.StationId, Actor.Operator(opId), ct));
        Assert.Equal(SessionOperationStatus.StationOffline, openOffline.Status);

        // Richiesta creata con postazione offline -> AcceptAccessRequestAsync restituisce StationOffline.
        var req = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(enrolled1.StationId, SessionTestHelpers.T0, ct));
        Assert.True(req.IsOk);

        var acceptOffline = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.AcceptAccessRequestAsync(req.AccessRequestId!.Value, Actor.Operator(opId), ct));
        Assert.Equal(SessionOperationStatus.StationOffline, acceptOffline.Status);

        // Postazione 2: sessione aperta online, poi agente scollegato -> EndSessionAsync riesce e EndSession resta Pending.
        var (station2, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(station2, Actor.Operator(opId), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        await agent2.DisposeAsync();
        await TimerTimeProvider.WaitUntilAsync(() =>
        {
            var tracker = factory.Services.GetRequiredService<Underdome.Server.Agents.StationPresenceTracker>();
            return tracker.Get(station2).Connectivity == ConnectivityState.Offline;
        }, "passaggio postazione 2 a Offline");

        time.Advance(TimeSpan.FromMinutes(30));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(opId), cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.NotNull(ended.CommandId);

        var cmd = await factory.WithDbAsync(db =>
            db.Commands.AsNoTracking().SingleAsync(c => c.Id == ended.CommandId!.Value, ct));
        Assert.Equal(CommandType.EndSession, cmd.Type);
        Assert.Equal(CommandStatus.Pending, cmd.Status);

        var station2State = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == station2).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Closing, station2State);
    }
}
