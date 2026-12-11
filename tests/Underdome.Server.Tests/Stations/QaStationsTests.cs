using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Stations;

// Test indipendenti di qa-engineer (piano 011): transazioni esterne su rifiuto e rollback,
// Paused/Resumed in InGame e con attori non ammessi, validazione argomenti.
public sealed class QaStationsTests
{
    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task Apply_InsideOuterTransaction_RejectedTransitionDefersSaveToCaller()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var ct = TestContext.Current.CancellationToken;

        Guid stationId;
        await using (var setup = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(setup, 1);
        }

        // Caso 1: rifiuto dentro transazione esterna con commit del chiamante.
        await using (var db = testDb.CreateContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var svc = new StationStateService(db, time, logger);
            var rejected = await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), "outer-reject", ct);

            Assert.False(rejected.IsSuccess);
            Assert.Equal(StationState.Off, rejected.State);
            Assert.Equal(StationTransitionError.NotAllowed, rejected.Error);

            // Prima di SaveChangesAsync + CommitAsync del chiamante, un altro contesto non vede AuditEntry.
            await using (var reader = testDb.CreateContext())
            {
                Assert.Empty(await reader.AuditEntries.AsNoTracking()
                    .Where(a => a.Action == AuditActions.StateTransitionRejected)
                    .ToListAsync(ct));
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        await using (var verify = testDb.CreateContext())
        {
            var entry = Assert.Single(await verify.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.StateTransitionRejected)
                .ToListAsync(ct));
            Assert.Equal(stationId.ToString(), entry.TargetId);
            Assert.Contains("outer-reject", entry.DetailsJson, StringComparison.Ordinal);
        }

        // Caso 2: rifiuto dentro transazione esterna con rollback -> nessun secondo AuditEntry persistito.
        await using (var db = testDb.CreateContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var svc = new StationStateService(db, time, logger);
            var rejected = await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), "outer-rollback", ct);

            Assert.False(rejected.IsSuccess);
            await db.SaveChangesAsync(ct);
            await tx.RollbackAsync(ct);
        }

        await using (var verifyAfterRollback = testDb.CreateContext())
        {
            var audits = await verifyAfterRollback.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.StateTransitionRejected)
                .ToListAsync(ct);
            Assert.Single(audits);
        }
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_InsideOuterTransaction_RolledBackSuccessLeavesDatabaseUnchanged()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var ct = TestContext.Current.CancellationToken;

        Guid stationId;
        await using (var setup = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(setup, 2);
        }

        await using (var db = testDb.CreateContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var svc = new StationStateService(db, time, logger);
            var res = await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), "rollback-test", ct);

            Assert.True(res.IsSuccess);
            Assert.Equal(StationState.Booting, res.State);

            await db.SaveChangesAsync(ct);
            await tx.RollbackAsync(ct);
        }

        await using (var verify = testDb.CreateContext())
        {
            var station = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, ct);
            Assert.Equal(StationState.Off, station.CurrentState);
            Assert.Equal(0L, station.StateVersion);
            Assert.Empty(await verify.StationStateEvents.AsNoTracking().ToListAsync(ct));
        }
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "SC-13")]
    public async Task Apply_PausedAndResumedInInGame_ValidatesWithoutEventAndRejectsNonOperators()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;

        Guid stationId;
        await using (var db = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(db, 3);
            var svc = new StationStateService(db, time, logger);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), null, ct)).IsSuccess);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), null, ct)).IsSuccess);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), null, ct)).IsSuccess);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.SessionOpened, Actor.Operator(opId), null, ct)).IsSuccess);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.FirstGameStarted, Actor.Agent(stationId), null, ct)).IsSuccess);

            var eventsBefore = await db.StationStateEvents.CountAsync(ct);
            var versionBefore = (await db.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, ct)).StateVersion;

            // Operatore in InGame: Paused e Resumed riescono senza scrivere StationStateEvent ne' incrementare StateVersion.
            var paused = await svc.ApplyAsync(stationId, StationTrigger.Paused, Actor.Operator(opId), null, ct);
            var resumed = await svc.ApplyAsync(stationId, StationTrigger.Resumed, Actor.Operator(opId), null, ct);
            Assert.True(paused.IsSuccess);
            Assert.Equal(StationState.InGame, paused.State);
            Assert.True(resumed.IsSuccess);
            Assert.Equal(StationState.InGame, resumed.State);

            Assert.Equal(eventsBefore, await db.StationStateEvents.CountAsync(ct));
            Assert.Equal(versionBefore, (await db.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, ct)).StateVersion);

            // Client o Agent non possono mettere in pausa / riprendere -> SourceNotAllowed + AuditEntry.
            var clientPaused = await svc.ApplyAsync(stationId, StationTrigger.Paused, Actor.Client(stationId), null, ct);
            var agentResumed = await svc.ApplyAsync(stationId, StationTrigger.Resumed, Actor.Agent(stationId), null, ct);

            Assert.False(clientPaused.IsSuccess);
            Assert.Equal(StationTransitionError.SourceNotAllowed, clientPaused.Error);
            Assert.False(agentResumed.IsSuccess);
            Assert.Equal(StationTransitionError.SourceNotAllowed, agentResumed.Error);

            Assert.Equal(eventsBefore, await db.StationStateEvents.CountAsync(ct));
            var rejectedAudits = await db.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.StateTransitionRejected)
                .ToListAsync(ct);
            Assert.Equal(2, rejectedAudits.Count);
        }
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_NullActor_ThrowsArgumentNullException()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        await using var db = testDb.CreateContext();
        var svc = new StationStateService(db, time, new FakeLogger<StationStateService>());

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            svc.ApplyAsync(Guid.CreateVersion7(), StationTrigger.AgentStarted, null!, null, TestContext.Current.CancellationToken));
    }
}
