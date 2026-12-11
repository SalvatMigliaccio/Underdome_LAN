using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: TR-04, NF-04, AG-02, AG-04, CV-01, CV-02, SC-10, TR-06, PN-05, SC-13
// Integrazione piano 013 (par. 6 criteri 1-10, par. 7 casi di test).
public sealed class EventIngestionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
    private static readonly Actor Operator = Actor.Operator(Guid.Parse("11111111-1111-7111-8111-111111111111"));

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Criterion1_ResentBatchAfterReconnection_CreatesNoDuplicatesAndKeepsBillUnchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        Assert.True(open.IsOk);
        var sessionId = open.SessionId!.Value;

        var ev1 = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId, "valorant.exe"));
        var ev2 = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(10)), 2, AgentEventType.GameStarted, T0.AddMinutes(10), SessionTestHelpers.Game(sessionId, "cs2.exe"));
        var ev3 = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(20)), 3, AgentEventType.GameStopped, T0.AddMinutes(20), SessionTestHelpers.Game(sessionId, "cs2.exe"));

        time.Advance(TimeSpan.FromMinutes(20));

        var firstAck = await agent.ReportEventsAsync(ev1, ev2, ev3);
        Assert.Equal(3L, firstAck.LastSequence);
        Assert.Empty(firstAck.Rejected);

        // Stesso lotto rimandato per intero dopo riconnessione (caso obbligatorio billing-rules).
        var secondAck = await agent.ReportEventsAsync(ev1, ev2, ev3);
        Assert.Equal(3L, secondAck.LastSequence);
        Assert.Empty(secondAck.Rejected);

        time.Advance(TimeSpan.FromMinutes(40)); // T0 + 60m
        var end = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, Operator, cancellationToken: ct));
        Assert.True(end.IsOk);
        Assert.NotNull(end.Bill);
        Assert.Equal(300L, end.Bill!.AmountCents);

        var sessionEvents = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId)
            .ToListAsync(ct));
        Assert.Single(sessionEvents, e => e.Type == SessionEventType.FirstGameStarted);
        Assert.Single(sessionEvents, e => e.Type == SessionEventType.GameStarted);
        Assert.Single(sessionEvents, e => e.Type == SessionEventType.GameStopped);

        var firstGame = Assert.Single(sessionEvents, e => e.Type == SessionEventType.FirstGameStarted);
        Assert.Equal(ev1.EventId, firstGame.Id);
        Assert.Equal(SessionEventSource.Agent, firstGame.Source);
        Assert.Equal(1L, firstGame.AgentSequence);
        Assert.Equal(T0, firstGame.OccurredAt);
        Assert.Equal(T0.AddMinutes(20), firstGame.RecordedAt);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task Criterion2_OutOfOrderAndSequenceGap_AppliesInOrderAndStopsBeforeGap()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01", localState: StationState.Off);

        // Lotto [3, 1, 2]: Off -> Booting -> Cleaning -> Ready.
        var ev3 = new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupSucceeded, T0, null);
        var ev1 = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted));
        var ev2 = new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession));

        var ack1 = await agent.ReportEventsAsync(ev3, ev1, ev2);
        Assert.Equal(3L, ack1.LastSequence);
        Assert.Empty(ack1.Rejected);

        var stateAfterFirst = await GetStationStateAsync(factory, enrolled.StationId, ct);
        Assert.Equal(StationState.Ready, stateAfterFirst);

        // Lotto [4, 6]: buco alla 5 -> applica 4, non applica 6, Ack = 4.
        var ev4 = new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.AccessRequested, T0, null);
        var ev6 = new AgentEvent(Guid.CreateVersion7(T0), 6, AgentEventType.CleanupStarted, T0, null);

        var ack2 = await agent.ReportEventsAsync(ev4, ev6);
        Assert.Equal(4L, ack2.LastSequence);
        Assert.Empty(ack2.Rejected);
        Assert.Equal(StationState.AccessRequested, await GetStationStateAsync(factory, enrolled.StationId, ct));

        var cleanupAuditBefore = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CleanupStarted)
            .ToListAsync(ct));
        Assert.Empty(cleanupAuditBefore);

        // Rinvio [5, 6] -> Ack = 6.
        var ev5 = new AgentEvent(Guid.CreateVersion7(T0), 5, AgentEventType.AccessCancelled, T0, null);
        var ack3 = await agent.ReportEventsAsync(ev5, ev6);
        Assert.Equal(6L, ack3.LastSequence);
        Assert.Empty(ack3.Rejected);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, enrolled.StationId, ct));

        var cleanupAuditAfter = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CleanupStarted)
            .ToListAsync(ct));
        Assert.Single(cleanupAuditAfter);
    }

    [Fact]
    [Trait("Req", "NF-04")]
    [Trait("Req", "TR-04")]
    public async Task Criterion3_ServerRestartOnSameDatabase_ResumesSequenceAndRecognizesSavedEvents()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sharedDataDir = new TempDirectory("ingestion-restart");
        var sharedSettings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Storage:DataDirectory"] = sharedDataDir.Path,
        };

        var time = new TimerTimeProvider(T0);
        string token;
        Guid stationId;
        Guid sessionId;
        AgentEvent ev1;
        AgentEvent ev2;

        // Prima istanza del server: lotto 1-2.
        await using (var factory1 = SessionTestHelpers.CreateHost(time, sharedSettings))
        {
            var enrolled = await FakeAgent.EnrollAsync(factory1, 1, "AA-BB-CC-DD-EE-01");
            token = enrolled.Token;
            stationId = enrolled.StationId;
            await SessionTestHelpers.BringStationToReadyAsync(factory1, stationId, ct);

            await using var agent1 = await FakeAgent.ConnectAsync(factory1, token);
            await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

            var open = await SessionTestHelpers.WithSessionsAsync(factory1, s => s.OpenSessionAsync(stationId, Operator, ct));
            Assert.True(open.IsOk);
            sessionId = open.SessionId!.Value;

            ev1 = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId));
            ev2 = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(5)), 2, AgentEventType.GameStopped, T0.AddMinutes(5), SessionTestHelpers.Game(sessionId));
            time.Advance(TimeSpan.FromMinutes(5));

            var ack1 = await agent1.ReportEventsAsync(ev1, ev2);
            Assert.Equal(2L, ack1.LastSequence);
            Assert.Empty(ack1.Rejected);
        }

        SqliteConnection.ClearAllPools();

        // Seconda istanza del server sullo stesso database.
        await using (var factory2 = SessionTestHelpers.CreateHost(time, sharedSettings))
        {
            await using var agent2 = await FakeAgent.ConnectAsync(factory2, token);
            var hello2 = await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 2);
            Assert.Equal(2L, hello2.ServerLastSequence);

            // Rinvio di 1-2 senza duplicati.
            var resendAck = await agent2.ReportEventsAsync(ev1, ev2);
            Assert.Equal(2L, resendAck.LastSequence);
            Assert.Empty(resendAck.Rejected);

            // Stesso EventId con sequenza 3 (es. journal ripristinato) -> Rejected con Duplicate, nessuna riapplicazione.
            var duplicateIdEvent = new AgentEvent(ev1.EventId, 3, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId));
            var dupAck = await agent2.ReportEventsAsync(duplicateIdEvent);
            Assert.Equal(3L, dupAck.LastSequence);
            var rejected = Assert.Single(dupAck.Rejected);
            Assert.Equal(ev1.EventId, rejected.EventId);
            Assert.Equal(3L, rejected.Sequence);
            Assert.Equal(EventRejectionReason.Duplicate, rejected.Reason);

            var eventsInDb = await factory2.WithDbAsync(db => db.SessionEvents.AsNoTracking()
                .Where(e => e.SessionId == sessionId)
                .ToListAsync(ct));
            Assert.Single(eventsInDb, e => e.Id == ev1.EventId);
            Assert.Single(eventsInDb, e => e.Id == ev2.EventId);
        }
    }

    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "TR-04")]
    public async Task Criterion4_RejectedEvent_ReportsReasonAdvancesAckAndPreservesFollowingValidEvents()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // Postazione in Ready: CleanupSucceeded non ammesso, AccessRequested successivo ammesso.
        var badCleanup = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.CleanupSucceeded, T0, null);
        var validAccess = new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.AccessRequested, T0, null);

        var ack = await agent.ReportEventsAsync(badCleanup, validAccess);
        Assert.Equal(2L, ack.LastSequence);
        var rejected = Assert.Single(ack.Rejected);
        Assert.Equal(badCleanup.EventId, rejected.EventId);
        Assert.Equal(1L, rejected.Sequence);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, rejected.Reason);

        Assert.Equal(StationState.AccessRequested, await GetStationStateAsync(factory, stationId, ct));
        var lastSeq = await factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.LastAgentSequence)
            .SingleAsync(ct));
        Assert.Equal(2L, lastSeq);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "TR-04")]
    public async Task Criterion5_ClockSkewEvents_RejectedWithSingleAlertPerBatchWhileWithinToleranceApplies()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var skew1 = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.AccessRequested, T0.AddSeconds(121), null);
        var skew2 = new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.CleanupStarted, T0.AddSeconds(240), null);
        var ok = new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.AccessRequested, T0.AddSeconds(119), null);

        var ack = await agent.ReportEventsAsync(skew1, skew2, ok);
        Assert.Equal(3L, ack.LastSequence);
        Assert.Equal(2, ack.Rejected.Count);
        Assert.Equal(new RejectedEvent(skew1.EventId, 1, EventRejectionReason.ClockSkew), ack.Rejected[0]);
        Assert.Equal(new RejectedEvent(skew2.EventId, 2, EventRejectionReason.ClockSkew), ack.Rejected[1]);

        Assert.Equal(StationState.AccessRequested, await GetStationStateAsync(factory, stationId, ct));

        // Al piu' un avviso ClockSkew per lotto (par. 5.2 e par. 8).
        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == stationId && a.Type == AlertType.ClockSkew)
            .ToListAsync(ct));
        Assert.Single(alerts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "CV-01")]
    public async Task Criterion6_ForbiddenTriggerAndForeignSession_RejectedWithoutAffectingOtherStation()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        var (station2Id, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _1 = agent1;
        await using var _2 = agent2;

        // 1. Payload JSON costruito a mano con trigger "AccessAccepted": non deserializzabile (JsonException).
        const string handCraftedJson = """{"kind":"StateChanged","trigger":"AccessAccepted"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AgentEventPayload>(handCraftedJson, JsonDefaults.Options));

        // 1b. Anche su WebSocket SignalR diretto con JSON costruito a mano: l'invocazione fallisce senza cambiare stato.
        var enrolled3 = await FakeAgent.EnrollAsync(factory, 3, "AA-BB-CC-DD-EE-03");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled3.StationId, ct);
        var rawResponse = await SendRawSignalRReportEventsWithHandCraftedTriggerAsync(factory, enrolled3.Token, ct);
        Assert.Contains("\"error\"", rawResponse, StringComparison.Ordinal);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, enrolled3.StationId, ct));

        // 2. Valore numerico fuori da AgentStateTrigger (es. AccessAccepted = 10) -> Malformed.
        var forbiddenNumericTrigger = new AgentEvent(
            Guid.CreateVersion7(T0),
            1,
            AgentEventType.StateChanged,
            T0,
            new StateChangedPayload((AgentStateTrigger)StationTrigger.AccessAccepted));

        // 3. Sessione aperta sulla postazione 2; la postazione 1 prova a inviare FirstGameStarted per quella sessione.
        var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station2Id, Operator, ct));
        Assert.True(open2.IsOk);
        var session2Id = open2.SessionId!.Value;

        var foreignGame = new AgentEvent(
            Guid.CreateVersion7(T0),
            2,
            AgentEventType.FirstGameStarted,
            T0,
            SessionTestHelpers.Game(session2Id, "valorant.exe"));

        var ack = await agent1.ReportEventsAsync(forbiddenNumericTrigger, foreignGame);
        Assert.Equal(2L, ack.LastSequence);
        Assert.Equal(2, ack.Rejected.Count);
        Assert.Equal(new RejectedEvent(forbiddenNumericTrigger.EventId, 1, EventRejectionReason.Malformed), ack.Rejected[0]);
        Assert.Equal(new RejectedEvent(foreignGame.EventId, 2, EventRejectionReason.UnknownSession), ack.Rejected[1]);

        // Nessun cambiamento alla postazione 1 ne' alla postazione 2.
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, station1Id, ct));
        Assert.Equal(StationState.SessionOpen, await GetStationStateAsync(factory, station2Id, ct));

        var session2Events = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == session2Id)
            .ToListAsync(ct));
        Assert.DoesNotContain(session2Events, e => e.Type == SessionEventType.FirstGameStarted);
    }

    [Fact]
    [Trait("Req", "SC-10")]
    [Trait("Req", "CV-02")]
    public async Task Criterion7_CleanupFailedBlocksWithAlertAndRestartDuringCleaningRepeatsCleanupBeforeReady()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        // Postazione 1: Off -> Booting -> Cleaning, poi CleanupFailed("profile-delete") -> Blocked + avviso CleanupFailed.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", localState: StationState.Off);

        var ack1 = await agent1.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupFailed, T0, new CleanupFailedPayload("profile-delete")));
        Assert.Equal(3L, ack1.LastSequence);
        Assert.Empty(ack1.Rejected);
        Assert.Equal(StationState.Blocked, await GetStationStateAsync(factory, enrolled1.StationId, ct));

        var cleanupAlert = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled1.StationId && a.Type == AlertType.CleanupFailed)
            .SingleAsync(ct));
        Assert.Contains("profile-delete", cleanupAlert.DetailsJson, StringComparison.Ordinal);

        // Postazione 2: Cleaning -> AgentRestarted (Booting) -> BootCompletedNoSession (Cleaning) -> CleanupSucceeded (Ready).
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await using var agent2 = await FakeAgent.ConnectAsync(factory, enrolled2.Token);
        await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-02", localState: StationState.Off);

        await agent2.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)));
        Assert.Equal(StationState.Cleaning, await GetStationStateAsync(factory, enrolled2.StationId, ct));

        var restartAck = await agent2.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentRestarted)));
        Assert.Empty(restartAck.Rejected);
        Assert.Equal(StationState.Booting, await GetStationStateAsync(factory, enrolled2.StationId, ct));

        // Da Booting non si puo' saltare la pulizia verso Ready.
        var skipCleanup = new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.CleanupSucceeded, T0, null);
        var skipAck = await agent2.ReportEventsAsync(skipCleanup);
        Assert.Equal(4L, skipAck.LastSequence);
        Assert.Equal(EventRejectionReason.TransitionNotAllowed, Assert.Single(skipAck.Rejected).Reason);
        Assert.Equal(StationState.Booting, await GetStationStateAsync(factory, enrolled2.StationId, ct));

        var repeatCleanupAck = await agent2.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 5, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(T0), 6, AgentEventType.CleanupSucceeded, T0, null));
        Assert.Equal(6L, repeatCleanupAck.LastSequence);
        Assert.Empty(repeatCleanupAck.Rejected);
        Assert.Equal(StationState.Ready, await GetStationStateAsync(factory, enrolled2.StationId, ct));
    }

    [Fact]
    [Trait("Req", "TR-06")]
    public async Task Criterion8_GapDetected_PersistedAlertedAndBilledWhenUnresolved()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        Assert.True(open.IsOk);
        var sessionId = open.SessionId!.Value;

        var firstGame = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId));
        var ack1 = await agent.ReportEventsAsync(firstGame);
        Assert.Equal(1L, ack1.LastSequence);
        Assert.Empty(ack1.Rejected);

        // Buco non valido (To < From) -> Malformed.
        time.Advance(TimeSpan.FromMinutes(40));
        var badGap = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(40)), 2, AgentEventType.GapDetected, T0.AddMinutes(40),
            new GapPayload(sessionId, T0.AddMinutes(40), T0.AddMinutes(20)));
        var goodGap = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(40)), 3, AgentEventType.GapDetected, T0.AddMinutes(40),
            new GapPayload(sessionId, T0.AddMinutes(20), T0.AddMinutes(40)));

        var ack2 = await agent.ReportEventsAsync(badGap, goodGap);
        Assert.Equal(3L, ack2.LastSequence);
        Assert.Equal(new RejectedEvent(badGap.EventId, 2, EventRejectionReason.Malformed), Assert.Single(ack2.Rejected));

        // Chiusura a T0 + 60m.
        time.Advance(TimeSpan.FromMinutes(20));
        var end = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, Operator, cancellationToken: ct));
        Assert.True(end.IsOk);
        Assert.NotNull(end.Bill);
        Assert.Equal(300L, end.Bill!.AmountCents);
        Assert.Equal(1, end.Bill.UnresolvedGaps);

        var gapEvent = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .Where(e => e.SessionId == sessionId && e.Type == SessionEventType.GapDetected)
            .SingleAsync(ct));
        Assert.Equal(goodGap.EventId, gapEvent.Id);
        Assert.Equal(SessionEventSource.Agent, gapEvent.Source);
        Assert.Equal(3L, gapEvent.AgentSequence);

        var gapAlert = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == stationId && a.SessionId == sessionId && a.Type == AlertType.SessionGap)
            .SingleAsync(ct));
        Assert.NotNull(gapAlert.DetailsJson);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-04")]
    public async Task Criterion9_LateEventsAfterOfflineClose_BeforeClosedAtRecalculatesBill_AfterClosedAtDiscardedWithAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled.StationId, ct);

        // Sessione aperta a T0 mentre l'agente e' collegato, poi l'agente si scollega.
        Guid sessionId;
        await using (var agentBeforeDisconnect = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            await agentBeforeDisconnect.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
            var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(enrolled.StationId, Operator, ct));
            Assert.True(open.IsOk);
            sessionId = open.SessionId!.Value;
        }

        // Chiusura dal gestore a T0 + 45m (nessun gioco arrivato -> minimo 150 c).
        time.Advance(TimeSpan.FromMinutes(45));
        var closed = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, Operator, cancellationToken: ct));
        Assert.True(closed.IsOk);
        Assert.Equal(150L, closed.Bill!.AmountCents);

        // Agente si ricollega a T0 + 51m e manda FirstGameStarted T0+5m (<= ClosedAt) e GameStopped T0+50m (> ClosedAt).
        time.Advance(TimeSpan.FromMinutes(6));
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var hello = await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        Assert.Equal(0L, hello.ServerLastSequence);

        var lateStart = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(5)), 1, AgentEventType.FirstGameStarted, T0.AddMinutes(5), SessionTestHelpers.Game(sessionId));
        var afterCloseStop = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(50)), 2, AgentEventType.GameStopped, T0.AddMinutes(50), SessionTestHelpers.Game(sessionId));

        var ack = await agent.ReportEventsAsync(lateStart, afterCloseStop);
        Assert.Equal(2L, ack.LastSequence);
        var rejected = Assert.Single(ack.Rejected);
        Assert.Equal(afterCloseStop.EventId, rejected.EventId);
        Assert.Equal(2L, rejected.Sequence);
        Assert.Equal(EventRejectionReason.SessionClosed, rejected.Reason);

        // Conto ricalcolato: 40 min (T0+5m -> T0+45m) a 300 c/h = 200 c.
        var session = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(200L, session.AmountCents);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(200L, bill!.AmountCents);
        Assert.Equal(2400L, bill.EffectiveSeconds);

        var recalcAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.BillRecalculated && a.TargetId == sessionId.ToString())
            .ToListAsync(ct));
        Assert.Single(recalcAudits);

        var afterCloseAlerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == sessionId && a.Type == AlertType.EventAfterClose)
            .ToListAsync(ct));
        Assert.Single(afterCloseAlerts);
        Assert.Contains(afterCloseStop.EventId.ToString(), afterCloseAlerts[0].DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-04")]
    public async Task Criterion9_LateEventOnPaidSession_RecalculatesAndRaisesEventAfterCloseAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;

        time.Advance(TimeSpan.FromMinutes(45));
        await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(sessionId, Operator, cancellationToken: ct));
        var settled = await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: true, Operator, ct));
        Assert.True(settled.IsOk);

        var lateStart = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(5)), 1, AgentEventType.FirstGameStarted, T0.AddMinutes(5), SessionTestHelpers.Game(sessionId));
        var ack = await agent.ReportEventsAsync(lateStart);
        Assert.Equal(1L, ack.LastSequence);
        Assert.Empty(ack.Rejected);

        var session = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(200L, session.AmountCents);

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.SessionId == sessionId && a.Type == AlertType.EventAfterClose)
            .ToListAsync(ct));
        Assert.Single(alerts);
    }

    [Fact]
    [Trait("Req", "PN-05")]
    [Trait("Req", "AG-04")]
    public async Task Criterion10_ReportAlert_IdempotentByAlertIdSanitizesTextsAndDoesNotChangeState()
    {
        var ct = TestContext.Current.CancellationToken;
        using var sharedDataDir = new TempDirectory("alert-restart");
        var sharedSettings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Storage:DataDirectory"] = sharedDataDir.Path,
        };

        var time = new TimerTimeProvider(T0);
        string token;
        Guid stationId;
        var staffAlertId = Guid.CreateVersion7(T0);
        var rawMessage = "Aiuto\u0000\r\n\u001b[31m" + new string('X', 2000);
        var staffAlert = new AgentAlert(staffAlertId, AgentAlertType.StaffCall, T0, "bad<code>!", rawMessage);

        await using (var factory1 = SessionTestHelpers.CreateHost(time, sharedSettings))
        {
            var enrolled = await FakeAgent.EnrollAsync(factory1, 1, "AA-BB-CC-DD-EE-01");
            token = enrolled.Token;
            stationId = enrolled.StationId;
            await SessionTestHelpers.BringStationToReadyAsync(factory1, stationId, ct);

            await using var agent = await FakeAgent.ConnectAsync(factory1, token);
            await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

            // Stesso AlertId inviato due volte -> un solo avviso.
            await agent.ReportAlertAsync(staffAlert);
            await agent.ReportAlertAsync(staffAlert);

            // CleanupFailed via ReportAlert: crea avviso CleanupFailed ma NON cambia lo stato (resta Ready).
            var cleanupAlertId = Guid.CreateVersion7(T0);
            await agent.ReportAlertAsync(new AgentAlert(cleanupAlertId, AgentAlertType.CleanupFailed, T0, "disk_full-1", "Disco pieno"));
            Assert.Equal(StationState.Ready, await GetStationStateAsync(factory1, stationId, ct));

            // AgentError -> avviso AgentError.
            var errorAlertId = Guid.CreateVersion7(T0);
            await agent.ReportAlertAsync(new AgentAlert(errorAlertId, AgentAlertType.AgentError, T0, "pipe.err", "Pipe chiusa"));

            var alerts = await factory1.WithDbAsync(db => db.Alerts.AsNoTracking()
                .Where(a => a.StationId == stationId)
                .ToListAsync(ct));

            var staffRow = Assert.Single(alerts, a => a.Type == AlertType.StaffCall);
            using var doc = JsonDocument.Parse(staffRow.DetailsJson!);
            Assert.Equal(staffAlertId, doc.RootElement.GetProperty("agentAlertId").GetGuid());
            Assert.Equal("invalid", doc.RootElement.GetProperty("code").GetString());
            var cleanedMessage = doc.RootElement.GetProperty("message").GetString()!;
            Assert.Equal(500, cleanedMessage.Length);
            Assert.DoesNotContain(cleanedMessage, char.IsControl);

            Assert.Single(alerts, a => a.Type == AlertType.CleanupFailed);
            Assert.Single(alerts, a => a.Type == AlertType.AgentError);
        }

        SqliteConnection.ClearAllPools();

        // Idempotenza anche dopo riavvio del server (stesso database).
        await using (var factory2 = SessionTestHelpers.CreateHost(time, sharedSettings))
        {
            await using var agent2 = await FakeAgent.ConnectAsync(factory2, token);
            await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
            await agent2.ReportAlertAsync(staffAlert);

            var staffAlerts = await factory2.WithDbAsync(db => db.Alerts.AsNoTracking()
                .Where(a => a.StationId == stationId && a.Type == AlertType.StaffCall)
                .ToListAsync(ct));
            Assert.Single(staffAlerts);
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task ReportEvents_BatchOf201Events_ThrowsBatchTooLargeAndAppliesNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var events = Enumerable.Range(1, 201)
            .Select(seq => new AgentEvent(Guid.CreateVersion7(T0), seq, AgentEventType.CleanupStarted, T0, null))
            .ToList();

        var ex = await Assert.ThrowsAsync<HubException>(() => agent.ReportEventsAsync(new EventBatch(events)));
        Assert.Contains(AgentProtocol.Errors.BatchTooLarge, ex.Message, StringComparison.Ordinal);

        var lastSeq = await factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.LastAgentSequence)
            .SingleAsync(ct));
        Assert.Equal(0L, lastSeq);

        var audits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CleanupStarted)
            .ToListAsync(ct));
        Assert.Empty(audits);
    }

    [Fact]
    [Trait("Req", "NF-04")]
    [Trait("Req", "TR-04")]
    public async Task Hello_LastAckedSequenceAheadOfServer_LogsWarningRaisesSequenceAheadAlertAndReturnsServerSequence()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastAgentSequence, 2L), ct));

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var hello = await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 5);

        Assert.Equal(2L, hello.ServerLastSequence);

        var logs = factory.Logs.GetSnapshot();
        Assert.Contains(logs, r => r.Level == LogLevel.Warning && r.Id.Id == 1359);

        var alert = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId && a.Type == AlertType.AgentError)
            .SingleAsync(ct));
        using var doc = JsonDocument.Parse(alert.DetailsJson!);
        Assert.Equal("sequence-ahead", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(5L, doc.RootElement.GetProperty("lastAckedSequence").GetInt64());
        Assert.Equal(2L, doc.RootElement.GetProperty("serverLastSequence").GetInt64());

        // Il server accetta di nuovo da LastAgentSequence + 1 (seq 3).
        var ack = await agent.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.CleanupStarted, T0, null));
        Assert.Equal(3L, ack.LastSequence);
        Assert.Empty(ack.Rejected);
    }

    [Fact]
    [Trait("Req", "NF-04")]
    [Trait("Req", "SC-13")]
    public async Task Hello_RepeatedSequenceAheadWhileAlertUnacknowledged_DoesNotDuplicateAlert()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastAgentSequence, 2L), ct));

        await using (var a1 = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 5);
        }

        await using (var a2 = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            await a2.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 5);
        }

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == enrolled.StationId && a.Type == AlertType.AgentError)
            .ToListAsync(ct));
        Assert.Single(alerts);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "PN-07")]
    public async Task SecurityFix1_BackdatedSessionEventsAndOutOfBoundsGap_RejectedWithClockSkew_WhileOfflineCloseSucceeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        // Postazione 1: sessione aperta a T0, agente sempre connesso.
        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _1 = agent1;

        var open1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station1Id, Operator, ct));
        var session1Id = open1.SessionId!.Value;

        // 1. FirstGameStarted al 1970-01-01 su sessione aperta -> ClockSkew.
        var epochStart = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, DateTimeOffset.UnixEpoch, SessionTestHelpers.Game(session1Id));

        // 2. FirstGameStarted legittimo a T0+10m -> applicato.
        time.Advance(TimeSpan.FromMinutes(10));
        var realStart = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(10)), 2, AgentEventType.FirstGameStarted, T0.AddMinutes(10), SessionTestHelpers.Game(session1Id));

        // 3. GapDetected con 0001-01-01..9999-12-31 -> ClockSkew.
        var insaneGap = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(10)), 3, AgentEventType.GapDetected, T0.AddMinutes(10),
            new GapPayload(session1Id, DateTimeOffset.MinValue, DateTimeOffset.MaxValue));

        var ack1 = await agent1.ReportEventsAsync(epochStart, realStart, insaneGap);
        Assert.Equal(3L, ack1.LastSequence);
        Assert.Equal(2, ack1.Rejected.Count);
        Assert.Equal(new RejectedEvent(epochStart.EventId, 1, EventRejectionReason.ClockSkew), ack1.Rejected[0]);
        Assert.Equal(new RejectedEvent(insaneGap.EventId, 3, EventRejectionReason.ClockSkew), ack1.Rejected[1]);

        // 4. A T0+60m, agente connesso ininterrottamente tenta CloseRequested retrodatato:
        //    - prima di OpenedAt (T0-10m) -> ClockSkew;
        //    - prima di FirstGameStarted (T0+2m) -> ClockSkew;
        //    - dopo FirstGameStarted ma retrodatato mentre connesso (T0+15m) -> ClockSkew.
        time.Advance(TimeSpan.FromMinutes(50)); // T0 + 60m
        var closeBeforeOpen = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(60)), 4, AgentEventType.CloseRequested, T0.AddMinutes(-10), new SessionRefPayload(session1Id));
        var closeBeforeGame = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(60)), 5, AgentEventType.CloseRequested, T0.AddMinutes(2), new SessionRefPayload(session1Id));
        var closeBackdatedOnline = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(60)), 6, AgentEventType.CloseRequested, T0.AddMinutes(15), new SessionRefPayload(session1Id));

        var ack2 = await agent1.ReportEventsAsync(closeBeforeOpen, closeBeforeGame, closeBackdatedOnline);
        Assert.Equal(6L, ack2.LastSequence);
        Assert.Equal(3, ack2.Rejected.Count);
        Assert.All(ack2.Rejected, r => Assert.Equal(EventRejectionReason.ClockSkew, r.Reason));
        Assert.Equal(StationState.InGame, await GetStationStateAsync(factory, station1Id, ct));

        // 5. Chiusura e pagamento da gestore; poi evento tardivo FirstGameStarted al 1970-01-01 su sessione chiusa e pagata -> ClockSkew (conto intatto).
        var end1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(session1Id, Operator, cancellationToken: ct));
        Assert.True(end1.IsOk);
        Assert.Equal(250L, end1.Bill!.AmountCents); // 50 min (T0+10m -> T0+60m) = 250 c
        Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(session1Id, paid: true, Operator, ct))).IsOk);

        var epochLate = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(60)), 7, AgentEventType.FirstGameStarted, DateTimeOffset.UnixEpoch, SessionTestHelpers.Game(session1Id));
        var ack3 = await agent1.ReportEventsAsync(epochLate);
        Assert.Equal(7L, ack3.LastSequence);
        Assert.Equal(new RejectedEvent(epochLate.EventId, 7, EventRejectionReason.ClockSkew), Assert.Single(ack3.Rejected));
        Assert.Equal(250L, (await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(session1Id, ct)))!.AmountCents);

        // 6. CloseRequested realmente accodato offline prima della riconnessione -> riesce.
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled2.StationId, ct);
        Guid session2Id;
        var t2 = time.GetUtcNow();
        await using (var a2Before = await FakeAgent.ConnectAsync(factory, enrolled2.Token))
        {
            await a2Before.HelloAsync(mac: "AA-BB-CC-DD-EE-02");
            var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(enrolled2.StationId, Operator, ct));
            session2Id = open2.SessionId!.Value;
            await a2Before.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(t2), 1, AgentEventType.FirstGameStarted, t2, SessionTestHelpers.Game(session2Id)));
        }

        // Offline per 40m: il cliente ha chiuso alle t2+30m, agente si ricollega alle t2+40m.
        time.Advance(TimeSpan.FromMinutes(40));
        await using var a2After = await FakeAgent.ConnectAsync(factory, enrolled2.Token);
        await a2After.HelloAsync(mac: "AA-BB-CC-DD-EE-02", lastAckedSequence: 1);
        var offlineClose = new AgentEvent(Guid.CreateVersion7(t2.AddMinutes(30)), 2, AgentEventType.CloseRequested, t2.AddMinutes(30), new SessionRefPayload(session2Id));
        var ackOffline = await a2After.ReportEventsAsync(offlineClose);
        Assert.Equal(2L, ackOffline.LastSequence);
        Assert.Empty(ackOffline.Rejected);
        Assert.Equal(StationState.Closing, await GetStationStateAsync(factory, enrolled2.StationId, ct));
        Assert.Equal(150L, (await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(session2Id, ct)))!.AmountCents);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-04")]
    public async Task SecurityFix1b_BackdatedCloseRequestedAfterReconnectOrQ23Replacement_Rejected_WhileOfflineCloseAfterLastContactSucceeds()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0); // 15:00:00Z
        await using var factory = SessionTestHelpers.CreateHost(time);

        // (a) Postazione 1: sessione aperta a 15:00, heartbeat fino a 18:59:50, poi sostituzione connessione Q23 a 19:00:00
        //     e tentativo di CloseRequested retrodatato a 15:01:00 -> rifiutato con ClockSkew, sessione resta Open.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled1.StationId, ct);
        await using var a1Initial = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await a1Initial.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        var open1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(enrolled1.StationId, Operator, ct));
        var session1Id = open1.SessionId!.Value;
        var ackStart1 = await a1Initial.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(session1Id)));
        Assert.Empty(ackStart1.Rejected);

        // (b) Postazione 2: sessione aperta a 15:00, ultimo contatto (heartbeat) a 15:10, poi disconnessione offline.
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await SessionTestHelpers.BringStationToReadyAsync(factory, enrolled2.StationId, ct);
        Guid session2Id;
        await using (var a2Before = await FakeAgent.ConnectAsync(factory, enrolled2.Token))
        {
            await a2Before.HelloAsync(mac: "AA-BB-CC-DD-EE-02");
            var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(enrolled2.StationId, Operator, ct));
            session2Id = open2.SessionId!.Value;
            var ackStart2 = await a2Before.ReportEventsAsync(
                new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(session2Id)));
            Assert.Empty(ackStart2.Rejected);

            time.Advance(TimeSpan.FromMinutes(10)); // 15:10:00Z
            await a2Before.HeartbeatAsync(StationState.InGame);
        }

        // Postazione 1 resta online inviando heartbeat periodici fino alle 18:59:50Z.
        for (var i = 0; i < 7; i++)
        {
            time.Advance(TimeSpan.FromMinutes(30)); // 15:40 .. 18:40
            await a1Initial.HeartbeatAsync(StationState.InGame);
        }

        time.Advance(TimeSpan.FromMinutes(19) + TimeSpan.FromSeconds(50)); // 18:59:50Z
        await a1Initial.HeartbeatAsync(StationState.InGame);

        // Alle 19:00:00Z: postazione 1 apre una nuova connessione (sostituzione Q23 senza chiudere prima a1Initial).
        time.Advance(TimeSpan.FromSeconds(10)); // 19:00:00Z
        await using var a1Replaced = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await a1Replaced.HelloAsync(mac: "AA-BB-CC-DD-EE-01", lastAckedSequence: 1);

        var forgedClose = new AgentEvent(
            Guid.CreateVersion7(T0.AddMinutes(1)),
            2,
            AgentEventType.CloseRequested,
            T0.AddMinutes(1), // 15:01:00Z
            new SessionRefPayload(session1Id));
        var ackForged = await a1Replaced.ReportEventsAsync(forgedClose);
        Assert.Equal(2L, ackForged.LastSequence);
        Assert.Equal(new RejectedEvent(forgedClose.EventId, 2, EventRejectionReason.ClockSkew), Assert.Single(ackForged.Rejected));

        var session1 = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session1Id, ct));
        Assert.Equal(SessionStatus.Open, session1.Status);
        Assert.Equal(StationState.InGame, await GetStationStateAsync(factory, enrolled1.StationId, ct));

        var skewAlert = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .SingleAsync(a => a.StationId == enrolled1.StationId && a.Type == AlertType.ClockSkew, ct));
        Assert.Contains("backdated-before-last-contact", skewAlert.DetailsJson, StringComparison.Ordinal);

        // Alle 19:00:00Z: postazione 2 si ricollega dopo essere stata offline dalle 15:10 e invia CloseRequested accodato alle 15:25.
        await using var a2After = await FakeAgent.ConnectAsync(factory, enrolled2.Token);
        await a2After.HelloAsync(mac: "AA-BB-CC-DD-EE-02", lastAckedSequence: 1);

        var legitOfflineClose = new AgentEvent(
            Guid.CreateVersion7(T0.AddMinutes(25)),
            2,
            AgentEventType.CloseRequested,
            T0.AddMinutes(25), // 15:25:00Z (> ultimo contatto 15:10:00Z)
            new SessionRefPayload(session2Id));
        var ackLegit = await a2After.ReportEventsAsync(legitOfflineClose);
        Assert.Equal(2L, ackLegit.LastSequence);
        Assert.Empty(ackLegit.Rejected);

        var session2 = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == session2Id, ct));
        Assert.Equal(SessionStatus.Closed, session2.Status);
        Assert.Equal(T0.AddMinutes(25), session2.ClosedAt);
        Assert.Equal(StationState.Closing, await GetStationStateAsync(factory, enrolled2.StationId, ct));

        var bill2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(session2Id, ct));
        Assert.NotNull(bill2);
        Assert.Equal(1500L, bill2!.EffectiveSeconds);
        Assert.Equal(1800L, bill2.BilledSeconds);
        Assert.Equal(150L, bill2.AmountCents);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "TR-03")]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-04")]
    public async Task SecurityFix2_ReenrollAfterSession_IncrementsEpochAndAllowsSequencesFromOneWithoutCollision()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        var first = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await SessionTestHelpers.BringStationToReadyAsync(factory, first.StationId, ct);

        await using (var agent1 = await FakeAgent.ConnectAsync(factory, first.Token))
        {
            await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
            var open1 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(first.StationId, Operator, ct));
            var s1 = open1.SessionId!.Value;

            var ack1 = await agent1.ReportEventsAsync(
                new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(s1)));
            Assert.Equal(1L, ack1.LastSequence);
            Assert.Empty(ack1.Rejected);

            time.Advance(TimeSpan.FromMinutes(30));
            Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.EndSessionAsync(s1, Operator, cancellationToken: ct))).IsOk);
            Assert.True((await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(s1, paid: true, Operator, ct))).IsOk);
            await agent1.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(30)), 2, AgentEventType.CleanupSucceeded, T0.AddMinutes(30), null));
        }

        // Re-enrollment sulla stessa postazione: LastAgentSequence = 0, EnrollmentEpoch incrementato.
        var second = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == second.StationId, ct));
        Assert.Equal(0L, station.LastAgentSequence);
        Assert.Equal(2, station.EnrollmentEpoch);

        await using var agent2 = await FakeAgent.ConnectAsync(factory, second.Token);
        var hello2 = await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        Assert.Equal(0L, hello2.ServerLastSequence);

        var t2 = time.GetUtcNow();
        var open2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(second.StationId, Operator, ct));
        var s2 = open2.SessionId!.Value;

        var start2 = new AgentEvent(Guid.CreateVersion7(t2), 1, AgentEventType.FirstGameStarted, t2, SessionTestHelpers.Game(s2));
        var ackStart2 = await agent2.ReportEventsAsync(start2);
        Assert.Equal(1L, ackStart2.LastSequence);
        Assert.Empty(ackStart2.Rejected);

        time.Advance(TimeSpan.FromMinutes(40));
        var close2 = new AgentEvent(Guid.CreateVersion7(t2.AddMinutes(40)), 2, AgentEventType.CloseRequested, t2.AddMinutes(40), new SessionRefPayload(s2));
        var ackClose2 = await agent2.ReportEventsAsync(close2);
        Assert.Equal(2L, ackClose2.LastSequence);
        Assert.Empty(ackClose2.Rejected);

        var bill2 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(s2, ct));
        Assert.NotNull(bill2);
        Assert.Equal(200L, bill2!.AmountCents); // 40 min a 300 c/h = 200 c
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "CV-02")]
    public async Task SecurityFix3_BootCompletedTriggers_ValidatedAuthoritativelyAgainstSessionAndMaintenanceCommand()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);

        // 1. Senza sessione aperta ne' comando EnterMaintenance: BootCompletedInGame, BootCompletedSessionOpen e BootCompletedMaintenance sono rifiutati.
        var e1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await using var a1 = await FakeAgent.ConnectAsync(factory, e1.Token);
        await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", localState: StationState.Off);

        var ack1 = await a1.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedInGame)),
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedSessionOpen)),
            new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedMaintenance)));
        Assert.Equal(4L, ack1.LastSequence);
        Assert.Equal(3, ack1.Rejected.Count);
        Assert.All(ack1.Rejected, r => Assert.Equal(EventRejectionReason.TransitionNotAllowed, r.Reason));
        Assert.Equal(StationState.Booting, await GetStationStateAsync(factory, e1.StationId, ct));

        // 2. Con comando EnterMaintenance attivo (senza sessione): BootCompletedMaintenance riesce -> Maintenance.
        var e2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(e2.StationId, CommandType.EnterMaintenance, null, Operator, ct);
            Assert.True(issued.IsIssued);
        }

        await using var a2 = await FakeAgent.ConnectAsync(factory, e2.Token);
        await a2.HelloAsync(mac: "AA-BB-CC-DD-EE-02", localState: StationState.Off);
        var ack2 = await a2.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedMaintenance)));
        Assert.Equal(2L, ack2.LastSequence);
        Assert.Empty(ack2.Rejected);
        Assert.Equal(StationState.Maintenance, await GetStationStateAsync(factory, e2.StationId, ct));

        // 3. Con sessione aperta (senza FirstGameStarted): BootCompletedNoSession, BootCompletedMaintenance e BootCompletedInGame rifiutati;
        //    BootCompletedSessionOpen riesce (D-26).
        var (station3Id, a3) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 3, ct);
        await using var _3 = a3;
        var open3 = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(station3Id, Operator, ct));
        Assert.True(open3.IsOk);

        var ack3 = await a3.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.AgentRestarted)),
            new AgentEvent(Guid.CreateVersion7(T0), 2, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(T0), 3, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedMaintenance)),
            new AgentEvent(Guid.CreateVersion7(T0), 4, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedInGame)),
            new AgentEvent(Guid.CreateVersion7(T0), 5, AgentEventType.StateChanged, T0, new StateChangedPayload(AgentStateTrigger.BootCompletedSessionOpen)));
        Assert.Equal(5L, ack3.LastSequence);
        Assert.Equal(3, ack3.Rejected.Count);
        Assert.All(ack3.Rejected, r => Assert.Equal(EventRejectionReason.TransitionNotAllowed, r.Reason));
        Assert.Equal(StationState.SessionOpen, await GetStationStateAsync(factory, station3Id, ct));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-05")]
    [Trait("Req", "NF-04")]
    public async Task SecurityFix4_ReportAlert_ConcurrentDedupRateLimitAndOccurredAtNormalization()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time, new Dictionary<string, string?>
        {
            ["Agents:AlertRateLimit:PermitLimit"] = "3",
            ["Agents:AlertRateLimit:WindowSeconds"] = "60",
        });

        var (station1Id, agent1) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        var (station2Id, agent2) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 2, ct);
        await using var _1 = agent1;
        await using var _2 = agent2;

        // 1. Deduplicazione atomica su indice unico IX_Alerts_StationId_AgentAlertId anche in concorrenza.
        var sharedAlertId = Guid.CreateVersion7(T0);
        var dupAlert = new AgentAlert(sharedAlertId, AgentAlertType.StaffCall, T0, "dup", "Chiamata");
        await Task.WhenAll(
            agent1.ReportAlertAsync(dupAlert),
            agent1.ReportAlertAsync(dupAlert));

        var afterConcurrent = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.StationId == station1Id && a.AgentAlertId == sharedAlertId)
            .ToListAsync(ct));
        Assert.Single(afterConcurrent);

        // 2. OccurredAt nel futuro (+300s) -> normalizzato a now, rawOccurredAt salvato, Warning 1363.
        var futureAlertId = Guid.CreateVersion7(T0.AddSeconds(1));
        var rawFuture = T0.AddSeconds(300);
        await agent1.ReportAlertAsync(new AgentAlert(futureAlertId, AgentAlertType.AgentError, rawFuture, "clock", "Ora futura"));

        var futureRow = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .SingleAsync(a => a.StationId == station1Id && a.AgentAlertId == futureAlertId, ct));
        using (var doc = JsonDocument.Parse(futureRow.DetailsJson!))
        {
            Assert.Equal(T0, doc.RootElement.GetProperty("occurredAt").GetDateTimeOffset());
            Assert.Equal(rawFuture, doc.RootElement.GetProperty("rawOccurredAt").GetDateTimeOffset());
        }

        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning && r.Id.Id == 1363);

        // 3. Quarta chiamata nella stessa finestra di 60 s (limite = 3) -> HubException("rate-limited") + Warning 1362, nulla scritto su DB.
        var fourthId = Guid.CreateVersion7(T0.AddSeconds(2));
        var rateEx = await Assert.ThrowsAsync<HubException>(() =>
            agent1.ReportAlertAsync(new AgentAlert(fourthId, AgentAlertType.StaffCall, T0, "flood", "Troppi")));
        Assert.Contains(AgentProtocol.Errors.RateLimited, rateEx.Message, StringComparison.Ordinal);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning && r.Id.Id == 1362);
        Assert.False(await factory.WithDbAsync(db => db.Alerts.AsNoTracking().AnyAsync(a => a.AgentAlertId == fourthId, ct)));

        // La postazione 2 ha un budget indipendente e riesce.
        await agent2.ReportAlertAsync(new AgentAlert(fourthId, AgentAlertType.StaffCall, T0, "ok", "PC 2"));
        Assert.True(await factory.WithDbAsync(db => db.Alerts.AsNoTracking().AnyAsync(a => a.StationId == station2Id && a.AgentAlertId == fourthId, ct)));

        // Dopo 60 s la finestra si azzera e postazione 1 puo' inviare di nuovo (anche con OccurredAt troppo vecchio -> normalizzato).
        time.Advance(TimeSpan.FromSeconds(60));
        var oldAlertId = Guid.CreateVersion7(T0.AddSeconds(60));
        await agent1.ReportAlertAsync(new AgentAlert(oldAlertId, AgentAlertType.StaffCall, T0.AddDays(-10), "old", "Vecchio"));
        var oldRow = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .SingleAsync(a => a.StationId == station1Id && a.AgentAlertId == oldAlertId, ct));
        using (var docOld = JsonDocument.Parse(oldRow.DetailsJson!))
        {
            Assert.Equal(T0.AddSeconds(60), docOld.RootElement.GetProperty("occurredAt").GetDateTimeOffset());
            Assert.Equal(T0.AddDays(-10), docOld.RootElement.GetProperty("rawOccurredAt").GetDateTimeOffset());
        }
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-13")]
    [InlineData("Agents:AlertRateLimit:PermitLimit", "0")]
    [InlineData("Agents:AlertRateLimit:WindowSeconds", "0")]
    public async Task SecurityFix4_InvalidAlertRateLimitOptions_FailsStartupWithEventId1002(string key, string value)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            [key] = value,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);
        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
    }

    [Fact]
    [Trait("Req", "AG-04")]
    [Trait("Req", "CV-02")]
    [Trait("Req", "TR-04")]
    public async Task CloseRequestedAndMaintenanceCompleted_ApplyExpectedTransitionsAndPostCommitNotifications()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Operator, ct));
        var sessionId = open.SessionId!.Value;

        var startEv = new AgentEvent(Guid.CreateVersion7(T0), 1, AgentEventType.FirstGameStarted, T0, SessionTestHelpers.Game(sessionId));
        var ack1 = await agent.ReportEventsAsync(startEv);
        Assert.Equal(1L, ack1.LastSequence);
        Assert.Empty(ack1.Rejected);

        time.Advance(TimeSpan.FromMinutes(30));
        var closeEv = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(30)), 2, AgentEventType.CloseRequested, T0.AddMinutes(30), new SessionRefPayload(sessionId));
        var ack2 = await agent.ReportEventsAsync(closeEv);
        Assert.Equal(2L, ack2.LastSequence);
        Assert.Empty(ack2.Rejected);
        Assert.Equal(StationState.Closing, await GetStationStateAsync(factory, stationId, ct));

        var closeEventRow = await factory.WithDbAsync(db => db.SessionEvents.AsNoTracking()
            .SingleAsync(e => e.SessionId == sessionId && e.Type == SessionEventType.CloseRequested, ct));
        Assert.Equal(closeEv.EventId, closeEventRow.Id);
        Assert.Equal(SessionEventSource.Agent, closeEventRow.Source);
        Assert.Equal(2L, closeEventRow.AgentSequence);

        // Secondo CloseRequested su sessione gia' chiusa -> SessionClosed.
        var duplicateClose = new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(31)), 3, AgentEventType.CloseRequested, T0.AddMinutes(31), new SessionRefPayload(sessionId));
        time.Advance(TimeSpan.FromMinutes(1));
        var ack3 = await agent.ReportEventsAsync(duplicateClose);
        Assert.Equal(3L, ack3.LastSequence);
        Assert.Equal(EventRejectionReason.SessionClosed, Assert.Single(ack3.Rejected).Reason);

        // MaintenanceCompleted porta Maintenance -> Cleaning.
        await SessionTestHelpers.WithSessionsAsync(factory, s => s.SettleBillAsync(sessionId, paid: true, Operator, ct));
        await agent.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(31)), 4, AgentEventType.CleanupSucceeded, T0.AddMinutes(31), null));
        using (var scope = factory.Services.CreateScope())
        {
            var states = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var enterMaint = await states.ApplyAsync(stationId, StationTrigger.EnterMaintenance, Operator, "test", ct);
            Assert.True(enterMaint.IsSuccess);
        }

        var maintAck = await agent.ReportEventsAsync(new AgentEvent(Guid.CreateVersion7(T0.AddMinutes(31)), 5, AgentEventType.MaintenanceCompleted, T0.AddMinutes(31), null));
        Assert.Equal(5L, maintAck.LastSequence);
        Assert.Empty(maintAck.Rejected);
        Assert.Equal(StationState.Cleaning, await GetStationStateAsync(factory, stationId, ct));
    }

    private static Task<StationState> GetStationStateAsync(UnderdomeServerFactory factory, Guid stationId, CancellationToken ct) =>
        factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == stationId)
            .Select(s => s.CurrentState)
            .SingleAsync(ct));

    private static async Task<string> SendRawSignalRReportEventsWithHandCraftedTriggerAsync(
        UnderdomeServerFactory factory,
        string token,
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
            "AA-BB-CC-DD-EE-03",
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
            {"type":1,"invocationId":"2","target":"ReportEvents","arguments":[{"events":[{"eventId":"{{{eventId}}}","sequence":1,"type":0,"occurredAt":"2026-12-12T15:00:00Z","payload":{"kind":"StateChanged","trigger":"AccessAccepted"}}]}]}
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
