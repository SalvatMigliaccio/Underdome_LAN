using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Sessions;

// Req: TR-01, TR-02, TR-03, TR-04, NF-04, NF-06, NF-09, D-23 - snapshot tariffa/minimo, minimo anche senza giochi,
// primo gioco, ricalcolo dopo riavvio del server, cache mismatch BillRecalculated, validazione configurazione (piano 012, criteri 1-4).
public sealed class SessionSnapshotTests
{
    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-23")]
    public async Task OpenSession_SnapshotsRateAndMinimum_ImmuneToLaterRateAndMinimumChanges()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        var started = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId),
                ct));
        Assert.True(started.IsOk);

        // A T0+10m cambiano tariffa della postazione (500 c/h) e minimo di fatturazione (60 min).
        time.Advance(TimeSpan.FromMinutes(10));
        await factory.WithDbAsync(async db =>
        {
            db.StationRates.Add(new StationRate
            {
                Id = Guid.CreateVersion7(time.GetUtcNow()),
                StationId = stationId,
                CentsPerHour = 500,
                EffectiveFrom = time.GetUtcNow(),
                CreatedBy = opId,
            });
            var minSetting = await db.Settings.SingleAsync(s => s.Key == SettingKeys.BillingMinimumMinutes, ct);
            minSetting.Value = "60";
            minSetting.UpdatedAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return 0;
        });

        // Chiusura a T0+60m: devono valere gli snapshot (300 c/h, 30 min) -> 300 c.
        time.Advance(TimeSpan.FromMinutes(50));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(opId), cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.NotNull(ended.Bill);
        Assert.Equal(300L, ended.Bill.AmountCents);
        Assert.Equal(300L, ended.Bill.RateCentsPerHour);
        Assert.Equal(30, ended.Bill.MinimumMinutes);

        var entity = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(300L, entity.RateCentsPerHourSnapshot);
        Assert.Equal(30, entity.MinimumMinutesSnapshot);
        Assert.Equal(300L, entity.AmountCents);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(300L, bill.AmountCents);
        Assert.Equal(300L, bill.RateCentsPerHour);
        Assert.Equal(30, bill.MinimumMinutes);
    }

    [Fact]
    [Trait("Req", "TR-01")]
    [Trait("Req", "D-23")]
    public async Task OpenAndAccept_WithoutActiveRate_ReturnsNoRateConfiguredAndLeavesStateUnchanged()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        // Rimuove tutte le tariffe in vigore per la postazione 1 (ne lascia solo una futura).
        await factory.WithDbAsync(async db =>
        {
            await db.StationRates.Where(r => r.StationId == stationId).ExecuteDeleteAsync(ct);
            db.StationRates.Add(new StationRate
            {
                Id = Guid.CreateVersion7(SessionTestHelpers.T0),
                StationId = stationId,
                CentsPerHour = 350,
                EffectiveFrom = SessionTestHelpers.T0.AddHours(1),
            });
            await db.SaveChangesAsync(ct);
            return 0;
        });

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
        Assert.Equal(SessionOperationStatus.NoRateConfigured, opened.Status);

        var stateAfterOpen = await factory.WithDbAsync(db =>
            db.Stations.AsNoTracking().Where(s => s.Id == stationId).Select(s => s.CurrentState).SingleAsync(ct));
        Assert.Equal(StationState.Ready, stateAfterOpen);

        // Anche l'accettazione di una richiesta fallisce con NoRateConfigured e lascia la richiesta Pending.
        var created = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.CreateAccessRequestAsync(stationId, SessionTestHelpers.T0, ct));
        Assert.True(created.IsOk);

        var accepted = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.AcceptAccessRequestAsync(created.AccessRequestId!.Value, Actor.Operator(opId), ct));
        Assert.Equal(SessionOperationStatus.NoRateConfigured, accepted.Status);

        var sessionCount = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().CountAsync(ct));
        Assert.Equal(0, sessionCount);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public async Task CloseWithoutGames_ChargesExactMinimum()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        time.Advance(TimeSpan.FromMinutes(45));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(opId), cancellationToken: ct));
        Assert.True(ended.IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(150L, bill.AmountCents);
        Assert.True(bill.MinimumApplied);
        Assert.Equal(0L, bill.EffectiveSeconds);
        Assert.Equal(1800L, bill.BilledSeconds);
        Assert.Null(bill.TimeStartedAt);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public async Task SimulatorUnderMinimum_20Minutes_Charges200Cents()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        // Postazione 11 dal seed e' il simulatore a 400 c/h.
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 11, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(SessionTestHelpers.T0),
                SessionTestHelpers.T0,
                sequence: 1,
                SessionTestHelpers.Game(sessionId, "acc.exe"),
                ct))).IsOk);

        time.Advance(TimeSpan.FromMinutes(20));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(opId), cancellationToken: ct));
        Assert.True(ended.IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(200L, bill.AmountCents);
        Assert.True(bill.MinimumApplied);
        Assert.Equal(400L, bill.RateCentsPerHour);
        Assert.Equal(1200L, bill.EffectiveSeconds);
        Assert.Equal(1800L, bill.BilledSeconds);
    }

    [Fact]
    [Trait("Req", "TR-03")]
    public async Task TimeStartsAtFirstGame_SecondGameDoesNotShiftStartOrRetriggerInGame()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
        Assert.True(opened.IsOk);
        var sessionId = opened.SessionId!.Value;

        // Primo gioco a T0+10m
        var firstGameAt = SessionTestHelpers.T0.AddMinutes(10);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(firstGameAt),
                firstGameAt,
                sequence: 1,
                SessionTestHelpers.Game(sessionId, "game1.exe"),
                ct))).IsOk);

        // Secondo gioco a T0+20m
        var secondGameAt = SessionTestHelpers.T0.AddMinutes(20);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStartedAsync(
                sessionId,
                Guid.CreateVersion7(secondGameAt),
                secondGameAt,
                sequence: 2,
                SessionTestHelpers.Game(sessionId, "game2.exe"),
                ct))).IsOk);

        // Chiusura gioco a T0+30m (non ferma il tempo)
        var stoppedAt = SessionTestHelpers.T0.AddMinutes(30);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.True((await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.RecordGameStoppedAsync(
                sessionId,
                Guid.CreateVersion7(stoppedAt),
                stoppedAt,
                sequence: 3,
                SessionTestHelpers.Game(sessionId, "game2.exe"),
                ct))).IsOk);

        // Chiusura sessione a T0+50m -> 40 min effettivi -> 200 c.
        time.Advance(TimeSpan.FromMinutes(20));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(opId), cancellationToken: ct));
        Assert.True(ended.IsOk);

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(200L, bill.AmountCents);
        Assert.Equal(firstGameAt, bill.TimeStartedAt);
        Assert.Equal(2400L, bill.EffectiveSeconds);

        var events = await factory.WithDbAsync(db =>
            db.SessionEvents.AsNoTracking().Where(e => e.SessionId == sessionId).ToListAsync(ct));
        Assert.Single(events, e => e.Type == SessionEventType.FirstGameStarted);
        Assert.Single(events, e => e.Type == SessionEventType.GameStarted);
        Assert.Single(events, e => e.Type == SessionEventType.GameStopped);

        var inGameTransitions = await factory.WithDbAsync(db =>
            db.StationStateEvents.AsNoTracking()
                .Where(e => e.StationId == stationId && e.ToState == StationState.InGame)
                .ToListAsync(ct));
        Assert.Single(inGameTransitions);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-04")]
    public async Task OpenSession_AfterServerRestart_RecalculatesBillFromPersistedEventsAtNow()
    {
        using var dataDir = new TempDirectory("session-restart");
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);
        Guid sessionId;
        Guid stationId;

        var time1 = new TimerTimeProvider(SessionTestHelpers.T0);
        await using (var factory1 = AgentTestHost.Create(time1, new Dictionary<string, string?>
        {
            ["Storage:DataDirectory"] = dataDir.Path,
        }))
        {
            var prepared = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory1, 1, ct);
            stationId = prepared.StationId;
            await using var agent = prepared.Agent;

            var opened = await SessionTestHelpers.WithSessionsAsync(
                factory1,
                s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
            Assert.True(opened.IsOk);
            sessionId = opened.SessionId!.Value;

            var started = await SessionTestHelpers.WithSessionsAsync(
                factory1,
                s => s.RecordGameStartedAsync(
                    sessionId,
                    Guid.CreateVersion7(SessionTestHelpers.T0),
                    SessionTestHelpers.T0,
                    sequence: 1,
                    SessionTestHelpers.Game(sessionId),
                    ct));
            Assert.True(started.IsOk);
        }

        // Nuova fabbrica sulla stessa cartella dati, con ora = T0+45m -> 45 min a 300 c/h = 225 c.
        var time2 = new TimerTimeProvider(SessionTestHelpers.T0.AddMinutes(45));
        await using (var factory2 = AgentTestHost.Create(time2, new Dictionary<string, string?>
        {
            ["Storage:DataDirectory"] = dataDir.Path,
        }))
        {
            var bill = await SessionTestHelpers.WithSessionsAsync(factory2, s => s.GetBillAsync(sessionId, ct));
            Assert.NotNull(bill);
            Assert.Equal(225L, bill.AmountCents);
            Assert.Equal(2700L, bill.EffectiveSeconds);
            Assert.False(bill.MinimumApplied);
            Assert.Null(bill.ClosedAt);

            var view = await SessionTestHelpers.WithSessionsAsync(factory2, s => s.GetOpenSessionAsync(stationId, ct));
            Assert.NotNull(view);
            Assert.Equal(sessionId, view.SessionId);
            Assert.Equal(225L, view.AmountCents);
            Assert.Equal(2700L, view.EffectiveSeconds);
            Assert.False(view.IsPaused);
            Assert.Equal(SessionTestHelpers.T0.AddMinutes(45), view.ServerTime);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    [Trait("Req", "TR-04")]
    [Trait("Req", "NF-06")]
    public async Task GetBill_ClosedSessionWithStaleCache_RecalculatesLogsWarningAndWritesAudit()
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(SessionTestHelpers.T0);

        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, ct);
        await using var _ = agent;

        var opened = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.OpenSessionAsync(stationId, Actor.Operator(opId), ct));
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

        time.Advance(TimeSpan.FromMinutes(60));
        var ended = await SessionTestHelpers.WithSessionsAsync(
            factory,
            s => s.EndSessionAsync(sessionId, Actor.Operator(opId), cancellationToken: ct));
        Assert.True(ended.IsOk);
        Assert.Equal(300L, ended.Bill!.AmountCents);

        // Simula cache disallineata (come avverrebbe con un evento tardivo salvato dopo la chiusura).
        await factory.WithDbAsync(db =>
            db.Sessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.AmountCents, 999L), ct));

        var bill = await SessionTestHelpers.WithSessionsAsync(factory, s => s.GetBillAsync(sessionId, ct));
        Assert.NotNull(bill);
        Assert.Equal(300L, bill.AmountCents);

        Assert.Contains(
            factory.Logs.GetSnapshot(),
            r => r.Level == LogLevel.Warning && r.Id.Id == 1263);

        var audit = await factory.WithDbAsync(db =>
            db.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.BillRecalculated && a.TargetId == sessionId.ToString())
                .ToListAsync(ct));
        Assert.Single(audit);

        var refreshed = await factory.WithDbAsync(db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, ct));
        Assert.Equal(300L, refreshed.AmountCents);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("3601")]
    [Trait("Req", "NF-09")]
    [Trait("Req", "CV-03")]
    public async Task InvalidAccessRequestSweepInterval_FailsOnStartWithEventId1002(string invalidValue)
    {
        var time = new TimerTimeProvider(SessionTestHelpers.T0);
        await using var factory = AgentTestHost.Create(time, new Dictionary<string, string?>
        {
            ["AccessRequests:SweepIntervalSeconds"] = invalidValue,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => _ = factory.Server);
        Assert.Contains(ex.Records, r => r.Level == LogLevel.Critical && r.Id.Id == 1002);
    }
}
