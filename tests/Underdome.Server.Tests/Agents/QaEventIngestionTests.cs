using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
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
using Underdome.Server.Stations;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Test indipendenti aggiunti da qa-engineer (piano 013): lotti vuoti, sequenze duplicate nello stesso lotto,
// sequenze <= 0, EventId duplicato su nuova sequenza, EventId vuoto, batch/eventi nulli, ReportEvents/ReportAlert
// prima di Hello, persistenza DB di agentAlertId tra riavvii, confini ClockSkew, validazioni payload per tutti i tipi,
// ProcessName non validi, trigger vietati via WebSocket, isolamento cross-postazione, AccessRequested/AccessCancelled,
// CleanupFailed con ErrorCode non valido, MaintenanceCompleted, AgentRestarted con sessione aperta,
// GapDetected tardivo e CloseRequested su sessione chiusa, sanitizzazione completa ReportAlert.
// Req: TR-04, NF-04, AG-02, AG-04, CV-01, CV-02, SC-10, TR-06, PN-05, SC-13
public sealed class QaEventIngestionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
    private static readonly Actor Operator = Actor.Operator(Guid.Parse("22222222-2222-7222-8222-222222222222"));

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task ReportEvents_EmptyBatch_ReturnsCurrentLastSequenceAndEmptyRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (_, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var ack0 = await agent.ReportEventsAsync(new EventBatch([]));
        Assert.Equal(0L, ack0.LastSequence);
        Assert.Empty(ack0.Rejected);

        var ev1 = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.CleanupStarted, T0, null);
        var ack1 = await agent.ReportEventsAsync(ev1);
        Assert.Equal(1L, ack1.LastSequence);
        Assert.Empty(ack1.Rejected);

        var ackEmptyAfter = await agent.ReportEventsAsync(new EventBatch([]));
        Assert.Equal(1L, ackEmptyAfter.LastSequence);
        Assert.Empty(ackEmptyAfter.Rejected);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task ReportEvents_DuplicateSequencesWithinSameBatch_AppliedOnceWithoutException()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        Assert.True(open.IsOk);
        var sessionId = open.SessionId!.Value;

        // Sequenze duplicate [1, 1, 2] nello stesso lotto (anche con EventId diverso sulla seconda copia di seq 1).
        var ev1a = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId, "valorant.exe"));
        var ev1b = new AgentEvent(Guid.CreateVersion7(T0.AddSeconds(1)), 1, AgentEventType.GameStarted, T0.AddSeconds(1), SessionTestHelpers.Game(sessionId, "duplicate.exe"));
        var ev2 = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(10)), 2, AgentEventType.GameStarted, T0.AddMinutes(10), SessionTestHelpers.Game(sessionId, "cs2.exe"));

        time.Advance(TimeSpan.FromMinutes(10));
        var ack = await agent.ReportEventsAsync(ev1a, ev1b, ev2);
        Assert.Equal(2L, ack.LastSequence);
        Assert.Empty(ack.Rejected);

        var events = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId)
            .ToListAsync(ct));
        Assert.Single(events, e => e.Type == SessionEventType.FirstGameStarted);
        Assert.Single(events, e => e.Type == SessionEventType.GameStarted);
        Assert.DoesNotContain(events, e => e.Id == ev1b.EventId);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "SC-13")]
    public async Task ReportEvents_NonPositiveSequences_RejectedAsMalformedWithoutCorruptingLastSequence()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var seqNeg = new AgentEvent(Guid.CreateVersion7(T0), -1, AgentEventType.CleanupStarted, T0, null);
        var seqZero = new AgentEvent(Guid.CreateVersion7(T0), 0, AgentEventType.CleanupStarted, T0, null);

        var ackBadOnly = await agent.ReportEventsAsync(seqZero, seqNeg);
        Assert.Equal(0L, ackBadOnly.LastSequence);
        Assert.Equal(2, ackBadOnly.Rejected.Count);
        Assert.Equal(new RejectedEvent(seqNeg.EventId, -1, EventRejectionReason.Malformed), ackBadOnly.Rejected[0]);
        Assert.Equal(new RejectedEvent(seqZero.EventId, 0, EventRejectionReason.Malformed), ackBadOnly.Rejected[1]);
        Assert.Equal(0L, await GetLastSequenceAsync(factory, stationId, ct));

        // Lotto misto con sequenza <= 0 e sequenza valida 1: 1 si applica normalmente.
        var seqNeg2 = new AgentEvent(Guid.CreateVersion7(T0), -5, AgentEventType.CleanupStarted, T0, null);
        var seqOne = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.AccessRequested, T0, null);
        var ackMixed = await agent.ReportEventsAsync(seqOne, seqNeg2);
        Assert.Equal(1L, ackMixed.LastSequence);
        Assert.Equal(new RejectedEvent(seqNeg2.EventId, -5, EventRejectionReason.Malformed), Assert.Single(ackMixed.Rejected));
        Assert.Equal(1L, await GetLastSequenceAsync(factory, stationId, ct));
        Assert.Equal(StationState.AccessRequested, await GetStationStateAsync(factory, stationId, ct));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task ReportEvents_DuplicateEventIdWithNewSequence_RejectedAsDuplicateAdvancesAckAndKeepsBillUnchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;

        var sharedId = Guid.CreateVersion7(T0);
        var ev1 = new AgentEvent(sharedId, 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId, "valorant.exe"));
        var ev2 = new AgentEvent(sharedId, 2, AgentEventType.GameStarted, T0.AddMinutes(5), SessionTestHelpers.Game(sessionId, "valorant.exe"));

        time.Advance(TimeSpan.FromMinutes(5));
        var ack = await agent.ReportEventsAsync(ev1, ev2);
        Assert.Equal(2L, ack.LastSequence);
        var rejected = Assert.Single(ack.Rejected);
        Assert.Equal(new RejectedEvent(sharedId, 2, EventRejectionReason.Duplicate), rejected);

        time.Advance(TimeSpan.FromMinutes(55)); // T0 + 60m
        var end = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, Operator, cancellationToken: ct));
        Assert.True(end.IsOk);
        Assert.Equal(300L, end.Bill!.AmountCents);

        var sessionEvents = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId && e.Id == sharedId)
            .ToListAsync(ct));
        Assert.Single(sessionEvents);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "TR-04")]
    public async Task ReportEvents_EmptyEventIdAndUndefinedType_RejectedAsMalformedAndAdvancesAck()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var emptyId = new AgentEvent(Guid.Empty, 1, AgentEventType.CleanupStarted, T0, null);
        var invalidType = new AgentEvent(Guid.CreateVersion7(T0), 2, (AgentEventType)999, T0, null);
        var valid = new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.AccessRequested, T0, null);

        var ack = await agent.ReportEventsAsync(emptyId, invalidType, valid);
        Assert.Equal(3L, ack.LastSequence);
        Assert.Equal(2, ack.Rejected.Count);
        Assert.Equal(new RejectedEvent(Guid.Empty, 1, EventRejectionReason.Malformed), ack.Rejected[0]);
        Assert.Equal(new RejectedEvent(invalidType.EventId, 2, EventRejectionReason.Malformed), ack.Rejected[1]);
        Assert.Equal(StationState.AccessRequested, await GetStationStateAsync(factory, stationId, ct));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task ReportEvents_BeforeHelloAndNullInputs_ThrowsExpectedHubExceptionsWithoutApplying()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled.StationId, ct);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        // Prima di Hello -> hello-required.
        var beforeHelloEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.ReportEventsAsync(new EventBatch([])));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, beforeHelloEx.Message, StringComparison.Ordinal);

        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        // batch == null -> malformed.
        var nullBatchEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.Connection.InvokeAsync<EventAck>(AgentProtocol.ServerMethods.ReportEvents, (EventBatch?)null, ct));
        Assert.Contains(AgentProtocol.Errors.Malformed, nullBatchEx.Message, StringComparison.Ordinal);

        // batch.Events == null -> malformed.
        var nullListEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.ReportEventsAsync(new EventBatch(null!)));
        Assert.Contains(AgentProtocol.Errors.Malformed, nullListEx.Message, StringComparison.Ordinal);

        // elemento null nel lotto -> malformed, nulla applicato (neanche l'evento valido che precede il null).
        var validFirst = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.AccessRequested, T0, null);
        var nullItemEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.ReportEventsAsync(new EventBatch([validFirst, null!])));
        Assert.Contains(AgentProtocol.Errors.Malformed, nullItemEx.Message, StringComparison.Ordinal);

        Assert.Equal(0L, await GetLastSequenceAsync(factory, enrolled.StationId, ct));
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, enrolled.StationId, ct));
    }

    [Fact]
    [Trait("Req", "NF-04")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-04")]
    public async Task ServerRestart_PreservesSequenceAndReportAlertDbIdempotencyAndStationScoping()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sharedDataDir = new TempDirectory("qa-013-restart");
        var sharedSettings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Storage:DataDirectory"] = sharedDataDir.Path,
        };

        var time = new TimerTimeProvider(T0);
        string token1;
        string token2;
        Guid station1Id;
        Guid station2Id;
        var alertId1 = Guid.CreateVersion7(T0);
        var alertId2 = Guid.CreateVersion7(T0.AddSeconds(1));

        await using (var factory1 = SessionTestHelpers.CreateHost(time, sharedSettings))
        {
            var e1 = await FakeAgent.EnrollAsync(factory1, 1, "AA-BB-CC-DD-EE-01");
            var e2 = await FakeAgent.EnrollAsync(factory1, 2, "AA-BB-CC-DD-EE-02");
            token1 = e1.Token;
            token2 = e2.Token;
            station1Id = e1.StationId;
            station2Id = e2.StationId;

            await SessionTestHelpers.BringStationToReadyAsync(factory1, station1Id, ct);
            await SessionTestHelpers.BringStationToReadyAsync(factory1, station2Id, ct);

            await using var a1 = await FakeAgent.ConnectAsync(factory1, token1);
            await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

            var ack = await a1.ReportEventsAsync(
                new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.CleanupStarted, T0, null),
                new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.CleanupStarted, T0, null));
            Assert.Equal(2L, ack.LastSequence);

            await a1.ReportAlertAsync(new AgentAlert(alertId1, AgentAlertType.StaffCall, T0, "call-1", "Serve aiuto"));
            await a1.ReportAlertAsync(new AgentAlert(alertId2, AgentAlertType.AgentError, T0, "err-1", "Errore agente"));
        }

        SqliteConnection.ClearAllPools();

        // Nuova istanza sullo stesso DB: cache in memoria vuota, la deduplicazione deve avvenire sul DB.
        await using (var factory2 = SessionTestHelpers.CreateHost(time, sharedSettings))
        {
            await using var a1 = await FakeAgent.ConnectAsync(factory2, token1);
            var hello1 = await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 2);
            Assert.Equal(2L, hello1.ServerLastSequence);

            // Rinvio di entrambi gli AlertId dopo il riavvio -> idempotente (nessuna riga duplicata).
            await a1.ReportAlertAsync(new AgentAlert(alertId1, AgentAlertType.StaffCall, T0, "call-1", "Serve aiuto"));
            await a1.ReportAlertAsync(new AgentAlert(alertId2, AgentAlertType.AgentError, T0, "err-1", "Errore agente"));

            var station1Alerts = await factory2.WithDbAsync(db => db.Alerts.AsNoTracking()
                .Where(a => a.StationId == station1Id && (a.Type == AlertType.StaffCall || a.Type == AlertType.AgentError))
                .ToListAsync(ct));
            Assert.Equal(2, station1Alerts.Count);
            Assert.Single(station1Alerts, a => a.Type == AlertType.StaffCall);
            Assert.Single(station1Alerts, a => a.Type == AlertType.AgentError);

            // Un nuovo AlertId dopo il riavvio viene invece salvato.
            var alertId3 = Guid.CreateVersion7(T0.AddSeconds(2));
            await a1.ReportAlertAsync(new AgentAlert(alertId3, AgentAlertType.StaffCall, T0.AddSeconds(2), "call-3", "Nuova richiesta"));
            var station1StaffAlerts = await factory2.WithDbAsync(db => db.Alerts.AsNoTracking()
                .Where(a => a.StationId == station1Id && a.Type == AlertType.StaffCall)
                .ToListAsync(ct));
            Assert.Equal(2, station1StaffAlerts.Count);

            // Isolamento tra postazioni: la postazione 2 puo' usare lo stesso AlertId senza essere bloccata dalla 1.
            await using var a2 = await FakeAgent.ConnectAsync(factory2, token2);
            await a2.HelloAsync(mac: "AA-BB-CC-DD-EE-02");
            await a2.ReportAlertAsync(new AgentAlert(alertId1, AgentAlertType.StaffCall, T0, "call-2", "Aiuto PC 2"));

            var station2Alerts = await factory2.WithDbAsync(db => db.Alerts.AsNoTracking()
                .Where(a => a.StationId == station2Id && a.Type == AlertType.StaffCall)
                .ToListAsync(ct));
            Assert.Single(station2Alerts);
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "TR-04")]
    public async Task ClockSkew_ExactBoundaryAllowedAndMultipleSkewEventsRaiseSingleAlertPerBatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // Confine esatto: now + 120s e' ammesso; 121s, 180s, 300s nello stesso lotto -> tutti ClockSkew, 1 solo Alert.
        var atBoundary = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.CleanupStarted, T0.AddSeconds(120), null);
        var skew1 = new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.CleanupStarted, T0.AddSeconds(121), null);
        var skew2 = new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupStarted, T0.AddSeconds(180), null);
        var skew3 = new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.CleanupStarted, T0.AddSeconds(300), null);

        var ack1 = await agent.ReportEventsAsync(atBoundary, skew1, skew2, skew3);
        Assert.Equal(4L, ack1.LastSequence);
        Assert.Equal(3, ack1.Rejected.Count);
        Assert.All(ack1.Rejected, r => Assert.Equal(EventRejectionReason.ClockSkew, r.Reason));

        var alertsAfterBatch1 = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == stationId && a.Type == AlertType.ClockSkew)
            .ToListAsync(ct));
        Assert.Single(alertsAfterBatch1);

        // Secondo lotto con altro evento ClockSkew -> crea un secondo avviso (uno per lotto).
        var skewNextBatch = new AgentEvent(Guid.CreateVersion7(T0), 5, AgentEventType.CleanupStarted, T0.AddSeconds(200), null);
        var ack2 = await agent.ReportEventsAsync(skewNextBatch);
        Assert.Equal(5L, ack2.LastSequence);
        Assert.Equal(EventRejectionReason.ClockSkew, Assert.Single(ack2.Rejected).Reason);

        var alertsAfterBatch2 = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == stationId && a.Type == AlertType.ClockSkew)
            .ToListAsync(ct));
        Assert.Equal(2, alertsAfterBatch2.Count);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "AG-04")]
    public async Task PayloadValidation_WrongOrMissingPayloadForEveryEventType_RejectedAsMalformedAndAdvancesAck()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;
        var sessionRef = new SessionRefPayload(sessionId);
        var gamePayload = SessionTestHelpers.Game(sessionId);

        var malformedEvents = new AgentEvent[]
        {
            new(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, null),
            new(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 3, AgentEventType.AccessRequested, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 4, AgentEventType.AccessCancelled, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 5, AgentEventType.FirstGameStarted, T0, null),
            new(Guid.CreateVersion7(T0), 6, AgentEventType.FirstGameStarted, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 7, AgentEventType.FirstGameStarted, T0, new GamePayload(Guid.Empty, CatalogSeed.DefaultGameId, "game.exe")),
            new(Guid.CreateVersion7(T0), 8, AgentEventType.GameStarted, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 9, AgentEventType.GameStopped, T0, null),
            new(Guid.CreateVersion7(T0), 10, AgentEventType.GameStopped, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 11, AgentEventType.GameStopped, T0, new GamePayload(Guid.Empty, CatalogSeed.DefaultGameId, "game.exe")),
            new(Guid.CreateVersion7(T0), 12, AgentEventType.CloseRequested, T0, null),
            new(Guid.CreateVersion7(T0), 13, AgentEventType.CloseRequested, T0, gamePayload),
            new(Guid.CreateVersion7(T0), 14, AgentEventType.CloseRequested, T0, new SessionRefPayload(Guid.Empty)),
            new(Guid.CreateVersion7(T0), 15, AgentEventType.CleanupStarted, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 16, AgentEventType.CleanupSucceeded, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 17, AgentEventType.CleanupFailed, T0, null),
            new(Guid.CreateVersion7(T0), 18, AgentEventType.CleanupFailed, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 19, AgentEventType.CleanupFailed, T0, new CleanupFailedPayload(null!)),
            new(Guid.CreateVersion7(T0), 20, AgentEventType.GapDetected, T0, null),
            new(Guid.CreateVersion7(T0), 21, AgentEventType.GapDetected, T0, sessionRef),
            new(Guid.CreateVersion7(T0), 22, AgentEventType.GapDetected, T0, new GapPayload(Guid.Empty, T0, T0.AddMinutes(1))),
            new(Guid.CreateVersion7(T0), 23, AgentEventType.GapDetected, T0, new GapPayload(sessionId, T0.AddMinutes(5), T0)),
            new(Guid.CreateVersion7(T0), 24, AgentEventType.MaintenanceCompleted, T0, sessionRef),
        };

        var ack = await agent.ReportEventsAsync(malformedEvents);
        Assert.Equal(malformedEvents.Length, ack.LastSequence);
        Assert.Equal(malformedEvents.Length, ack.Rejected.Count);
        for (var i = 0; i < malformedEvents.Length; i++)
        {
            Assert.Equal(
                new RejectedEvent(malformedEvents[i].EventId, malformedEvents[i].Sequence, EventRejectionReason.Malformed),
                ack.Rejected[i]);
        }

        // La sessione e lo stato non sono stati alterati.
        Assert.Equal(StationState.SessionOpen, await GetStationStateAsync(factory, stationId, ct));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "AG-04")]
    public async Task GamePayload_InvalidProcessName_RejectedAsMalformed_WhileValidTrimmedAccepted()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;

        var bad1 = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, ""));
        var bad2 = new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.FirstGameStarted, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, "   "));
        var bad3 = new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.GameStarted, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, "game\u0000.exe"));
        var bad4 = new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.GameStopped, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, "game\n.exe"));
        var bad5 = new AgentEvent(Guid.CreateVersion7(T0), 5, AgentEventType.GameStopped, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, "game\t.exe"));
        var bad6 = new AgentEvent(Guid.CreateVersion7(T0), 6, AgentEventType.FirstGameStarted, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, new string('a', 261)));
        var good = new AgentEvent(Guid.CreateVersion7(T0), 7, AgentEventType.FirstGameStarted, T0, new GamePayload(sessionId, CatalogSeed.DefaultGameId, " valorant.exe "));

        var ack = await agent.ReportEventsAsync(bad1, bad2, bad3, bad4, bad5, bad6, good);
        Assert.Equal(7L, ack.LastSequence);
        Assert.Equal(6, ack.Rejected.Count);
        Assert.All(ack.Rejected, r => Assert.Equal(EventRejectionReason.Malformed, r.Reason));

        var ev = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .SingleAsync(e => e.SessionId == sessionId && e.Type == SessionEventType.FirstGameStarted, ct));
        Assert.Equal(good.EventId, ev.Id);
        Assert.Contains("\"processName\":\"valorant.exe\"", ev.PayloadJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AccessAccepted")]
    [InlineData("SessionOpened")]
    [InlineData("CleanupSucceeded")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "CV-01")]
    public async Task StateChanged_HandCraftedForbiddenTriggersInJson_RejectedOverRawSignalR(string forbiddenTrigger)
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var handCraftedPayload = $$"""{"kind":"StateChanged","trigger":"{{forbiddenTrigger}}"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentEventPayload>(handCraftedPayload, JsonDefaults.Options));

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled.StationId, ct);

        var rawResponse = await SendRawReportEventsWithTriggerAsync(factory, enrolled.Token, forbiddenTrigger, ct);
        Assert.Contains("\"error\"", rawResponse, StringComparison.Ordinal);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, enrolled.StationId, ct));
        Assert.Equal(0L, await GetLastSequenceAsync(factory, enrolled.StationId, ct));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "CV-01")]
    public async Task CrossStationIsolation_CloseRequestedGameStoppedGapDetectedWithForeignSession_RejectedAsUnknownSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        var (station2Id, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _1 = agent1;
        await using var _2 = agent2;

        // Postazione 2 apre sessione ed entra in InGame.
        var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station2Id, Operator, ct));
        var session2Id = open2.SessionId!.Value;
        await agent2.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(session2Id)));
        Assert.Equal(StationState.InGame, await GetStationStateAsync(factory, station2Id, ct));

        time.Advance(TimeSpan.FromMinutes(15));
        var unknownSessionId = Guid.CreateVersion7(T0);

        // Postazione 1 tenta CloseRequested, GameStopped, GapDetected sulla sessione di postazione 2 + sessione inesistente.
        var foreignClose = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(15)), 1, AgentEventType.CloseRequested, T0.AddMinutes(15), new SessionRefPayload(session2Id));
        var foreignStop = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(15)), 2, AgentEventType.GameStopped, T0.AddMinutes(15), SessionTestHelpers.Game(session2Id));
        var foreignGap = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(15)), 3, AgentEventType.GapDetected, T0.AddMinutes(15), new GapPayload(session2Id, T0.AddMinutes(5), T0.AddMinutes(10)));
        var missingClose = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(15)), 4, AgentEventType.CloseRequested, T0.AddMinutes(15), new SessionRefPayload(unknownSessionId));

        var ack = await agent1.ReportEventsAsync(foreignClose, foreignStop, foreignGap, missingClose);
        Assert.Equal(4L, ack.LastSequence);
        Assert.Equal(4, ack.Rejected.Count);
        Assert.All(ack.Rejected, r => Assert.Equal(EventRejectionReason.UnknownSession, r.Reason));

        // Nessun effetto sulla postazione 2 ne' sulla sua sessione.
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, station1Id, ct));
        Assert.Equal(StationState.InGame, await GetStationStateAsync(factory, station2Id, ct));

        var session2 = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session2Id, ct));
        Assert.Equal(SessionStatus.Open, session2.Status);

        var session2Events = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == session2Id)
            .ToListAsync(ct));
        Assert.DoesNotContain(session2Events, e => e.Type is SessionEventType.CloseRequested or SessionEventType.GameStopped or SessionEventType.GapDetected);

        var gapAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.Type == AlertType.SessionGap)
            .ToListAsync(ct));
        Assert.Empty(gapAlerts);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "AG-04")]
    public async Task AccessRequestedAndAccessCancelled_ViaReportEvents_AppliesTransitionsAndRejectsInvalidStates()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // Ready -> AccessCancelled fallisce; Ready -> AccessRequested riesce; doppio AccessRequested fallisce; AccessCancelled -> Ready.
        var cancelWhenReady = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.AccessCancelled, T0, null);
        var req1 = new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.AccessRequested, T0, null);
        var req2 = new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.AccessRequested, T0, null);
        var cancel1 = new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.AccessCancelled, T0, null);

        var ack = await agent.ReportEventsAsync(cancelWhenReady, req1, req2, cancel1);
        Assert.Equal(4L, ack.LastSequence);
        Assert.Equal(2, ack.Rejected.Count);
        Assert.Equal(new RejectedEvent(cancelWhenReady.EventId, 1, EventRejectionReason.TransitionNotAllowed), ack.Rejected[0]);
        Assert.Equal(new RejectedEvent(req2.EventId, 3, EventRejectionReason.TransitionNotAllowed), ack.Rejected[1]);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, stationId, ct));

        var requestRow = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking()
            .Where(r => r.StationId == stationId)
            .SingleAsync(ct));
        Assert.Equal(AccessRequestStatus.Cancelled, requestRow.Status);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    [Trait("Req", "SC-13")]
    public async Task CleanupFailed_LongOrControlErrorCode_SanitizedToInvalidBlocksStationAndRaisesAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        // Postazione 1 in Cleaning: ErrorCode di 65 caratteri -> sanitizzato a "invalid", Blocked + Alert CleanupFailed.
        var e1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await using var a1 = await FakeAgent.ConnectAsync(factory, e1.Token);
        await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", localState: StationState.Off);
        var ack1 = await a1.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupFailed, T0, new CleanupFailedPayload(new string('A', 65))));
        Assert.Equal(3L, ack1.LastSequence);
        Assert.Empty(ack1.Rejected);
        Assert.Equal(StationState.Blocked, await GetStationStateAsync(factory, e1.StationId, ct));

        var alert1 = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .SingleAsync(a => a.StationId == e1.StationId && a.Type == AlertType.CleanupFailed, ct));
        using (var doc1 = JsonDocument.Parse(alert1.DetailsJson!))
        {
            Assert.Equal("invalid", doc1.RootElement.GetProperty("errorCode").GetString());
        }

        // Postazione 2 in Cleaning: ErrorCode con caratteri di controllo -> sanitizzato a "invalid", Blocked + Alert CleanupFailed.
        var e2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await using var a2 = await FakeAgent.ConnectAsync(factory, e2.Token);
        await a2.HelloAsync(mac: "AA-BB-CC-DD-EE-02", localState: StationState.Off);
        var ack2 = await a2.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupFailed, T0, new CleanupFailedPayload("err\u0000\ncode")));
        Assert.Equal(3L, ack2.LastSequence);
        Assert.Empty(ack2.Rejected);
        Assert.Equal(StationState.Blocked, await GetStationStateAsync(factory, e2.StationId, ct));

        var alert2 = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .SingleAsync(a => a.StationId == e2.StationId && a.Type == AlertType.CleanupFailed, ct));
        using (var doc2 = JsonDocument.Parse(alert2.DetailsJson!))
        {
            Assert.Equal("invalid", doc2.RootElement.GetProperty("errorCode").GetString());
        }

        // Postazione 3 in Ready: CleanupFailed rifiutato con TransitionNotAllowed, nessun avviso creato.
        var (station3Id, a3) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 3, ct);
        await using var _3 = a3;
        var ack3 = await a3.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.CleanupFailed, T0, new CleanupFailedPayload("disk-err")));
        Assert.Equal(1L, ack3.LastSequence);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, Assert.Single(ack3.Rejected).Reason);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, station3Id, ct));

        var alert3Count = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .CountAsync(a => a.StationId == station3Id && a.Type == AlertType.CleanupFailed, ct));
        Assert.Equal(0, alert3Count);
    }

    [Fact]
    [Trait("Req", "CV-02")]
    [Trait("Req", "AG-04")]
    public async Task MaintenanceCompleted_InReadyRejected_InMaintenanceTransitionsToCleaningThenReady()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // In Ready -> TransitionNotAllowed.
        var badMaint = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.MaintenanceCompleted, T0, null);
        var ackBad = await agent.ReportEventsAsync(badMaint);
        Assert.Equal(1L, ackBad.LastSequence);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, Assert.Single(ackBad.Rejected).Reason);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, stationId, ct));

        // In Maintenance -> MaintenanceCompleted porta in Cleaning (MN-05/CV-02: pulizia obbligatoria prima di Ready), poi CleanupSucceeded -> Ready.
        using (var scope = factory.Services.CreateScope())
        {
            var states = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            Assert.True((await states.ApplyAsync(stationId, StationTrigger.EnterMaintenance, Operator, "qa", ct)).IsSuccess);
        }

        var ackMaint = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.MaintenanceCompleted, T0, null));
        Assert.Equal(2L, ackMaint.LastSequence);
        Assert.Empty(ackMaint.Rejected);
        Assert.Equal(StationState.Cleaning, await GetStationStateAsync(factory, stationId, ct));

        var ackClean = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupSucceeded, T0, null));
        Assert.Equal(3L, ackClean.LastSequence);
        Assert.Empty(ackClean.Rejected);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, stationId, ct));
    }

    [Fact]
    [Trait("Req", "TR-06")]
    [Trait("Req", "CV-02")]
    public async Task AgentRestarted_WithOpenSession_TransitionsToBootingWithoutClosingSession()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;

        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId)));
        Assert.Equal(StationState.InGame, await GetStationStateAsync(factory, stationId, ct));

        // AgentRestarted porta in Booting ma la sessione resta Open (piano 013 par. 5.2).
        var ackRestart = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentRestarted)));
        Assert.Equal(2L, ackRestart.LastSequence);
        Assert.Empty(ackRestart.Rejected);
        Assert.Equal(StationState.Booting, await GetStationStateAsync(factory, stationId, ct));

        var sessionAfterRestart = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(SessionStatus.Open, sessionAfterRestart.Status);

        var ackRecover = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedInGame)));
        Assert.Equal(3L, ackRecover.LastSequence);
        Assert.Empty(ackRecover.Rejected);
        Assert.Equal(StationState.InGame, await GetStationStateAsync(factory, stationId, ct));
    }

    [Fact]
    [Trait("Req", "TR-06")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-04")]
    public async Task LateGapDetected_OnClosedSession_BeforeClosedAtAppliesAndCountsUnresolvedGap_AfterClosedAtRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        // Postazione 1: chiusura offline senza primo gioco (minimo 150c), poi arrivano FirstGameStarted e GapDetected <= ClosedAt.
        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _1 = agent1;

        var open1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station1Id, Operator, ct));
        var session1Id = open1.SessionId!.Value;

        time.Advance(TimeSpan.FromMinutes(60));
        var close1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(session1Id, Operator, cancellationToken: ct));
        Assert.True(close1.IsOk);
        Assert.Equal(150L, close1.Bill!.AmountCents);

        var lateGame = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(5)), 1, AgentEventType.FirstGameStarted, T0.AddMinutes(5), SessionTestHelpers.Game(session1Id));
        var lateGap = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(40)), 2, AgentEventType.GapDetected, T0.AddMinutes(40),
            new GapPayload(session1Id, T0.AddMinutes(20), T0.AddMinutes(40)));
        var lateGapAfterClose = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(65)), 3, AgentEventType.GapDetected, T0.AddMinutes(65),
            new GapPayload(session1Id, T0.AddMinutes(61), T0.AddMinutes(65)));

        time.Advance(TimeSpan.FromMinutes(6)); // T0 + 66m
        var ack1 = await agent1.ReportEventsAsync(lateGame, lateGap, lateGapAfterClose);
        Assert.Equal(3L, ack1.LastSequence);
        var rejected = Assert.Single(ack1.Rejected);
        Assert.Equal(new RejectedEvent(lateGapAfterClose.EventId, 3, EventRejectionReason.SessionClosed), rejected);

        var bill1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(session1Id, ct));
        Assert.NotNull(bill1);
        Assert.Equal(275L, bill1!.AmountCents); // 55 min (T0+5m -> T0+60m) a 300 c/h = 275 c; buco non risolto fatturato.
        Assert.Equal(1, bill1.UnresolvedGaps);

        var sessionGapAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == session1Id && a.Type == AlertType.SessionGap)
            .ToListAsync(ct));
        Assert.Single(sessionGapAlerts);

        var recalcAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.BillRecalculated && a.TargetId == session1Id.ToString())
            .ToListAsync(ct));
        Assert.Single(recalcAudits);

        var afterCloseAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == session1Id && a.Type == AlertType.EventAfterClose)
            .ToListAsync(ct));
        Assert.Single(afterCloseAlerts);
        Assert.Contains(lateGapAfterClose.EventId.ToString(), afterCloseAlerts[0].DetailsJson, StringComparison.Ordinal);

        // Postazione 2: sessione chiusa e gia' Paid -> GapDetected tardivo (OccurredAt <= ClosedAt) applicato + EventAfterClose.
        var (station2Id, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _2 = agent2;

        var tStart2 = time.GetUtcNow();
        var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station2Id, Operator, ct));
        var session2Id = open2.SessionId!.Value;
        await agent2.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(tStart2), 1, AgentEventType.FirstGameStarted, tStart2, SessionTestHelpers.Game(session2Id)));

        time.Advance(TimeSpan.FromMinutes(60));
        await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(session2Id, Operator, cancellationToken: ct));
        var settle2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(session2Id, paid: true, Operator, ct));
        Assert.True(settle2.IsOk);

        var paidLateGap = new AgentEvent(Guid.CreateVersion7(tStart2.AddMinutes(30)), 2, AgentEventType.GapDetected, tStart2.AddMinutes(30),
            new GapPayload(session2Id, tStart2.AddMinutes(10), tStart2.AddMinutes(30)));
        var ack2 = await agent2.ReportEventsAsync(paidLateGap);
        Assert.Equal(2L, ack2.LastSequence);
        Assert.Empty(ack2.Rejected);

        var bill2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(session2Id, ct));
        Assert.Equal(300L, bill2!.AmountCents);
        Assert.Equal(1, bill2.UnresolvedGaps);

        var paidSessionAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == session2Id)
            .ToListAsync(ct));
        Assert.Single(paidSessionAlerts, a => a.Type == AlertType.SessionGap);
        Assert.Single(paidSessionAlerts, a => a.Type == AlertType.EventAfterClose);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-04")]
    public async Task CloseRequested_OnAlreadyClosedSession_RejectedAsSessionClosedAndAlertsOnlyWhenAfterClosedAt()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;

        time.Advance(TimeSpan.FromMinutes(30)); // ClosedAt = T0 + 30m
        var close = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, Operator, cancellationToken: ct));
        Assert.True(close.IsOk);

        // CloseRequested con OccurredAt <= ClosedAt -> SessionClosed, nessun EventAfterClose.
        var closeBefore = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(25)), 1, AgentEventType.CloseRequested, T0.AddMinutes(25), new SessionRefPayload(sessionId));
        var ack1 = await agent.ReportEventsAsync(closeBefore);
        Assert.Equal(1L, ack1.LastSequence);
        Assert.Equal(EventRejectionReason.SessionClosed, Assert.Single(ack1.Rejected).Reason);

        var alertsAfterBefore = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == sessionId && a.Type == AlertType.EventAfterClose)
            .ToListAsync(ct));
        Assert.Empty(alertsAfterBefore);

        // CloseRequested con OccurredAt > ClosedAt -> SessionClosed + EventAfterClose.
        time.Advance(TimeSpan.FromMinutes(5)); // T0 + 35m
        var closeAfter = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(35)), 2, AgentEventType.CloseRequested, T0.AddMinutes(35), new SessionRefPayload(sessionId));
        var ack2 = await agent.ReportEventsAsync(closeAfter);
        Assert.Equal(2L, ack2.LastSequence);
        Assert.Equal(EventRejectionReason.SessionClosed, Assert.Single(ack2.Rejected).Reason);

        var alertsAfterLater = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == sessionId && a.Type == AlertType.EventAfterClose)
            .ToListAsync(ct));
        Assert.Single(alertsAfterLater);
        Assert.Contains(closeAfter.EventId.ToString(), alertsAfterLater[0].DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-04")]
    [Trait("Req", "SC-13")]
    public async Task ReportAlert_BeforeHelloMalformedInputsAndCleanupFailedInCleaningState()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        // Prima di Hello -> hello-required.
        var helloReqEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.ReportAlertAsync(new AgentAlert(Guid.CreateVersion7(T0), AgentAlertType.StaffCall, T0, "ok", "ciao")));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, helloReqEx.Message, StringComparison.Ordinal);

        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01", localState: StationState.Off);

        // Input malformati: null, AlertId == Guid.Empty, Type non definito -> HubException("malformed").
        var nullEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.Connection.InvokeAsync(AgentProtocol.ServerMethods.ReportAlert, (AgentAlert?)null, ct));
        Assert.Contains(AgentProtocol.Errors.Malformed, nullEx.Message, StringComparison.Ordinal);

        var emptyIdEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.ReportAlertAsync(new AgentAlert(Guid.Empty, AgentAlertType.StaffCall, T0, "ok", "ciao")));
        Assert.Contains(AgentProtocol.Errors.Malformed, emptyIdEx.Message, StringComparison.Ordinal);

        var badTypeEx = await Assert.ThrowsAsync<HubException>(() =>
            agent.ReportAlertAsync(new AgentAlert(Guid.CreateVersion7(T0), (AgentAlertType)99, T0, "ok", "ciao")));
        Assert.Contains(AgentProtocol.Errors.Malformed, badTypeEx.Message, StringComparison.Ordinal);

        // Porta la postazione in Cleaning e invia ReportAlert(CleanupFailed): crea l'avviso ma NON cambia lo stato (Cleaning resta Cleaning).
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)));
        Assert.Equal(StationState.Cleaning, await GetStationStateAsync(factory, enrolled.StationId, ct));

        var cleanupAlertId = Guid.CreateVersion7(T0);
        await agent.ReportAlertAsync(new AgentAlert(cleanupAlertId, AgentAlertType.CleanupFailed, T0, "cleanup_warn", "Dettaglio"));
        Assert.Equal(StationState.Cleaning, await GetStationStateAsync(factory, enrolled.StationId, ct));

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId)
            .ToListAsync(ct));
        var alertRow = Assert.Single(alerts);
        Assert.Equal(AlertType.CleanupFailed, alertRow.Type);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-04")]
    [Trait("Req", "SC-13")]
    public async Task ReportAlert_SanitizesCodeAndMessageBoundaries()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var valid64 = new string('A', 60) + "_.-9";
        var invalid65 = new string('B', 65);

        // 1. Code valido 64 char, messaggio con HTML + caratteri di controllo + >500 char.
        var id1 = Guid.CreateVersion7(T0);
        var htmlPrefix = "<b>Alert</b>";
        var msg1 = "\u0000\u0007\r\n" + htmlPrefix + new string('Z', 600);
        await agent.ReportAlertAsync(new AgentAlert(id1, AgentAlertType.AgentError, T0, valid64, msg1));

        // 2. Code > 64 char -> "invalid"; messaggio solo caratteri di controllo -> null.
        var id2 = Guid.CreateVersion7(T0.AddSeconds(1));
        await agent.ReportAlertAsync(new AgentAlert(id2, AgentAlertType.StaffCall, T0, invalid65, "\u0000\r\n\t\u001b"));

        // 3. Code vuoto "" -> null; messaggio null -> null.
        var id3 = Guid.CreateVersion7(T0.AddSeconds(2));
        await agent.ReportAlertAsync(new AgentAlert(id3, AgentAlertType.StaffCall, T0, "", null));

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == stationId)
            .ToListAsync(ct));
        Assert.Equal(3, alerts.Count);

        var row1 = Assert.Single(alerts, a => a.DetailsJson!.Contains(id1.ToString(), StringComparison.Ordinal));
        using (var doc1 = JsonDocument.Parse(row1.DetailsJson!))
        {
            Assert.Equal(valid64, doc1.RootElement.GetProperty("code").GetString());
            var cleaned = doc1.RootElement.GetProperty("message").GetString()!;
            Assert.Equal(500, cleaned.Length);
            Assert.StartsWith(htmlPrefix, cleaned, StringComparison.Ordinal);
            Assert.DoesNotContain(cleaned, char.IsControl);
        }

        var row2 = Assert.Single(alerts, a => a.DetailsJson!.Contains(id2.ToString(), StringComparison.Ordinal));
        using (var doc2 = JsonDocument.Parse(row2.DetailsJson!))
        {
            Assert.Equal("invalid", doc2.RootElement.GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, doc2.RootElement.GetProperty("message").ValueKind);
        }

        var row3 = Assert.Single(alerts, a => a.DetailsJson!.Contains(id3.ToString(), StringComparison.Ordinal));
        using (var doc3 = JsonDocument.Parse(row3.DetailsJson!))
        {
            Assert.Equal(JsonValueKind.Null, doc3.RootElement.GetProperty("code").ValueKind);
            Assert.Equal(JsonValueKind.Null, doc3.RootElement.GetProperty("message").ValueKind);
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-04")]
    [Trait("Req", "PN-05")]
    public async Task Hello_ReconnectWithSameSequenceAhead_DoesNotDuplicateOpenAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastAgentSequence, 2L), ct));

        await using (var agent1 = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            var hello1 = await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 5);
            Assert.Equal(2L, hello1.ServerLastSequence);
        }

        await using (var agent2 = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            var hello2 = await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 5);
            Assert.Equal(2L, hello2.ServerLastSequence);
        }

        var seqAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId && a.Type == AlertType.AgentError)
            .ToListAsync(ct));
        Assert.Single(seqAlerts);
    }

    private static Task<StationState> GetStationStateAsync(UnderdomeServerFactory factory, Guid stationId, CancellationToken ct) =>
        factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.CurrentState)
            .SingleAsync(ct));

    private static Task<long> GetLastSequenceAsync(UnderdomeServerFactory factory, Guid stationId, CancellationToken ct) =>
        factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.LastAgentSequence)
            .SingleAsync(ct));

    private static async Task<string> SendRawReportEventsWithTriggerAsync(
        UnderdomeServerFactory factory,
        string token,
        string triggerName,
        CancellationToken ct)
    {
        var wsClient = factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = req => req.Headers.Authorization = "Bearer " + token;
        using var socket = await wsClient.ConnectAsync(new Uri(factory.Server.BaseAddress, AgentProtocol.HubPath), ct);

        await SendFrameAsync(socket, """{"protocol":"json","version":1}""", ct);
        _ = await ReceiveFrameAsync(socket, ct);

        var helloArgs = JsonSerializer.Serialize(new AgentHello(
            AgentProtocol.Version,
            "test-1.0",
            "AA-BB-CC-DD-EE-01",
            StationState.Ready,
            null,
            0,
            null,
            0,
            T0), JsonDefaults.Options);
        await SendFrameAsync(socket, $$$"""{"type":1,"invocationId":"1","target":"Hello","arguments":[{{{helloArgs}}}]}""", ct);
        _ = await ReceiveFrameAsync(socket, ct);

        var eventId = Guid.CreateVersion7(T0);
        var rawBatch = $$$"""
            {"type":1,"invocationId":"2","target":"ReportEvents","arguments":[{"events":[{"eventId":"{{{eventId}}}","sequence":1,"type":0,"occurredAt":"2026-12-12T15:00:00Z","payload":{"kind":"StateChanged","trigger":"{{{triggerName}}}"}}]}]}
            """;
        await SendFrameAsync(socket, rawBatch, ct);
        return await ReceiveFrameAsync(socket, ct);
    }

    private static async Task SendFrameAsync(WebSocket socket, string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json + "\u001e");
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string> ReceiveFrameAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        var sb = new StringBuilder();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (sb.ToString().Contains('\u001e', StringComparison.Ordinal))
            {
                break;
            }
        }

        return sb.ToString();
    }
}
