using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Stations;

// Req: CV-01, NF-06 - transizioni ammesse, rifiutate, concorrenza ottimistica con retry,
// Paused/Resumed senza StationStateEvent e partecipazione a transazione esterna (piano 011, criteri 1 e 2).
public sealed class StationStateServiceTests
{
    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task Apply_AllowedAndRejectedTransitions_UpdatesStateWritesEventOrAuditsRejection()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logs = new FakeLogCollector();
        var logger = new FakeLogger<StationStateService>(logs);

        Guid stationId;
        await using (var seed = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(seed, 1);
        }

        // Off + AgentStarted (Agent) -> Booting + evento con ActorType = Agent.
        await using (var db = testDb.CreateContext())
        {
            var svc = new StationStateService(db, time, logger);
            var res = await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), "boot", TestContext.Current.CancellationToken);

            Assert.True(res.IsSuccess);
            Assert.Equal(StationState.Booting, res.State);
            Assert.Null(res.Error);
        }

        await using (var verify = testDb.CreateContext())
        {
            var station = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
            Assert.Equal(StationState.Booting, station.CurrentState);
            Assert.Equal(1L, station.StateVersion);

            var ev = Assert.Single(await verify.StationStateEvents.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
            Assert.Equal(stationId, ev.StationId);
            Assert.Equal(StationState.Off, ev.FromState);
            Assert.Equal(StationState.Booting, ev.ToState);
            Assert.Equal(StationTrigger.AgentStarted, ev.Trigger);
            Assert.Equal(TestData.T0, ev.OccurredAt);
            Assert.Equal(ActorType.Agent, ev.ActorType);
            Assert.Equal(stationId, ev.ActorId);
            Assert.Equal("boot", ev.Reason);
        }

        // Porta in Ready: Booting -> Cleaning -> Ready.
        time.SetUtcNow(TestData.T0.AddSeconds(5));
        await using (var db = testDb.CreateContext())
        {
            var svc = new StationStateService(db, time, logger);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), null, TestContext.Current.CancellationToken)).IsSuccess);
            Assert.True((await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), null, TestContext.Current.CancellationToken)).IsSuccess);
        }

        // Ready + CleanupSucceeded (Agent) -> rifiuto, stato invariato, Warning + AuditEntry StateTransitionRejected.
        time.SetUtcNow(TestData.T0.AddSeconds(15));
        await using (var db = testDb.CreateContext())
        {
            var svc = new StationStateService(db, time, logger);
            var rejected = await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), "unexpected", TestContext.Current.CancellationToken);

            Assert.False(rejected.IsSuccess);
            Assert.Equal(StationState.Ready, rejected.State);
            Assert.Equal(StationTransitionError.NotAllowed, rejected.Error);
        }

        await using (var verify = testDb.CreateContext())
        {
            var station = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
            Assert.Equal(StationState.Ready, station.CurrentState);
            Assert.Equal(3L, station.StateVersion);

            Assert.Equal(3, await verify.StationStateEvents.CountAsync(TestContext.Current.CancellationToken));

            var audit = Assert.Single(await verify.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.StateTransitionRejected)
                .ToListAsync(TestContext.Current.CancellationToken));
            Assert.Equal(ActorType.Agent, audit.ActorType);
            Assert.Equal(stationId, audit.ActorId);
            Assert.Equal("Station", audit.TargetType);
            Assert.Equal(stationId.ToString(), audit.TargetId);
            Assert.Contains("Ready", audit.DetailsJson, StringComparison.Ordinal);
            Assert.Contains("CleanupSucceeded", audit.DetailsJson, StringComparison.Ordinal);
            Assert.Contains("NotAllowed", audit.DetailsJson, StringComparison.Ordinal);
        }

        Assert.Contains(logs.GetSnapshot(), r => r.Level == Microsoft.Extensions.Logging.LogLevel.Warning && r.Id.Id == 1201);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "SC-13")]
    public async Task Apply_ForbiddenSource_RejectsWithSourceNotAllowedAndAudits()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var opId = Guid.CreateVersion7(TestData.T0);

        Guid stationId;
        await using (var db = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(db, 2);
            var svc = new StationStateService(db, time, logger);
            await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
        }

        // In Cleaning, CleanupSucceeded e' ammesso solo da Agent, mai da Operator.
        await using (var db = testDb.CreateContext())
        {
            var svc = new StationStateService(db, time, logger);
            var res = await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Operator(opId), null, TestContext.Current.CancellationToken);

            Assert.False(res.IsSuccess);
            Assert.Equal(StationState.Cleaning, res.State);
            Assert.Equal(StationTransitionError.SourceNotAllowed, res.Error);
        }

        await using (var verify = testDb.CreateContext())
        {
            var station = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
            Assert.Equal(StationState.Cleaning, station.CurrentState);
            var audit = Assert.Single(await verify.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.StateTransitionRejected)
                .ToListAsync(TestContext.Current.CancellationToken));
            Assert.Contains("SourceNotAllowed", audit.DetailsJson, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_ConcurrentTransitions_OneWinsAndOtherRetriesOnNewStateAndIsRejected()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var opId = Guid.CreateVersion7(TestData.T0);

        Guid stationId;
        await using (var setup = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(setup, 1);
            var svc = new StationStateService(setup, time, logger);
            await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
        }

        // Due contesti indipendenti: entrambi leggono la postazione in Ready (stessa StateVersion).
        await using var db1 = testDb.CreateContext();
        await using var db2 = testDb.CreateContext();
        var tracked1 = await db1.Stations.SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
        var tracked2 = await db2.Stations.SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
        Assert.Equal(StationState.Ready, tracked1.CurrentState);
        Assert.Equal(StationState.Ready, tracked2.CurrentState);
        Assert.Equal(tracked1.StateVersion, tracked2.StateVersion);

        var svc1 = new StationStateService(db1, time, logger);
        var svc2 = new StationStateService(db2, time, logger);

        // Il primo applica SessionOpened -> vince (SessionOpen, StateVersion + 1).
        time.SetUtcNow(TestData.T0.AddSeconds(1));
        var first = await svc1.ApplyAsync(stationId, StationTrigger.SessionOpened, Actor.Operator(opId), "panel", TestContext.Current.CancellationToken);
        Assert.True(first.IsSuccess);
        Assert.Equal(StationState.SessionOpen, first.State);

        // Il secondo tenta EnterMaintenance partendo dal Ready stantio -> DbUpdateConcurrencyException,
        // rilegge SessionOpen e riprova una volta -> rifiutato (NotAllowed), nessun evento spurio.
        time.SetUtcNow(TestData.T0.AddSeconds(2));
        var second = await svc2.ApplyAsync(stationId, StationTrigger.EnterMaintenance, Actor.Operator(opId), "maint", TestContext.Current.CancellationToken);
        Assert.False(second.IsSuccess);
        Assert.Equal(StationState.SessionOpen, second.State);
        Assert.Equal(StationTransitionError.NotAllowed, second.Error);

        await using var verify = testDb.CreateContext();
        var finalStation = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
        Assert.Equal(StationState.SessionOpen, finalStation.CurrentState);
        Assert.Equal(4L, finalStation.StateVersion);

        var events = await verify.StationStateEvents.AsNoTracking()
            .Where(e => e.StationId == stationId)
            .OrderBy(e => e.OccurredAt)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, events.Count);
        Assert.Equal(StationTrigger.SessionOpened, events[^1].Trigger);

        var rejection = Assert.Single(await verify.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.StateTransitionRejected)
            .ToListAsync(TestContext.Current.CancellationToken));
        Assert.Contains("SessionOpen", rejection.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("EnterMaintenance", rejection.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_ConcurrentTransitionStillValidAfterReload_RetriesOnceAndSucceeds()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var opId = Guid.CreateVersion7(TestData.T0);

        Guid stationId;
        await using (var setup = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(setup, 1);
            var svc = new StationStateService(setup, time, logger);
            await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
        }

        await using var db1 = testDb.CreateContext();
        await using var db2 = testDb.CreateContext();
        _ = await db1.Stations.SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
        _ = await db2.Stations.SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);

        // db1 porta Ready -> SessionOpen; db2 applica AgentRestarted (valido anche da SessionOpen, D-26).
        time.SetUtcNow(TestData.T0.AddSeconds(1));
        var res1 = await new StationStateService(db1, time, logger)
            .ApplyAsync(stationId, StationTrigger.SessionOpened, Actor.Operator(opId), null, TestContext.Current.CancellationToken);
        Assert.True(res1.IsSuccess);

        time.SetUtcNow(TestData.T0.AddSeconds(2));
        var res2 = await new StationStateService(db2, time, logger)
            .ApplyAsync(stationId, StationTrigger.AgentRestarted, Actor.Agent(stationId), "crash", TestContext.Current.CancellationToken);
        Assert.True(res2.IsSuccess);
        Assert.Equal(StationState.Booting, res2.State);

        await using var verify = testDb.CreateContext();
        var lastEvent = await verify.StationStateEvents.AsNoTracking()
            .Where(e => e.StationId == stationId)
            .OrderByDescending(e => e.OccurredAt)
            .FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal(StationState.SessionOpen, lastEvent.FromState);
        Assert.Equal(StationState.Booting, lastEvent.ToState);
        Assert.Equal(StationTrigger.AgentRestarted, lastEvent.Trigger);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_PausedAndResumed_ValidatesWithoutWritingStateEvent()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();
        var opId = Guid.CreateVersion7(TestData.T0);

        Guid stationId;
        await using (var db = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(db, 1);
            var svc = new StationStateService(db, time, logger);
            await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.BootCompletedNoSession, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);
            await svc.ApplyAsync(stationId, StationTrigger.CleanupSucceeded, Actor.Agent(stationId), null, TestContext.Current.CancellationToken);

            // In Ready, Paused e' rifiutato.
            var rejectedPause = await svc.ApplyAsync(stationId, StationTrigger.Paused, Actor.Operator(opId), null, TestContext.Current.CancellationToken);
            Assert.False(rejectedPause.IsSuccess);
            Assert.Equal(StationTransitionError.NotAllowed, rejectedPause.Error);

            // In SessionOpen, Paused e Resumed riescono senza creare StationStateEvent ne' incrementare StateVersion.
            await svc.ApplyAsync(stationId, StationTrigger.SessionOpened, Actor.Operator(opId), null, TestContext.Current.CancellationToken);
            var eventsBefore = await db.StationStateEvents.CountAsync(TestContext.Current.CancellationToken);
            var versionBefore = (await db.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken)).StateVersion;

            var paused = await svc.ApplyAsync(stationId, StationTrigger.Paused, Actor.Operator(opId), null, TestContext.Current.CancellationToken);
            var resumed = await svc.ApplyAsync(stationId, StationTrigger.Resumed, Actor.Operator(opId), null, TestContext.Current.CancellationToken);

            Assert.True(paused.IsSuccess);
            Assert.Equal(StationState.SessionOpen, paused.State);
            Assert.True(resumed.IsSuccess);
            Assert.Equal(StationState.SessionOpen, resumed.State);

            Assert.Equal(eventsBefore, await db.StationStateEvents.CountAsync(TestContext.Current.CancellationToken));
            var versionAfter = (await db.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken)).StateVersion;
            Assert.Equal(versionBefore, versionAfter);
        }
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_InsideOuterTransaction_DefersSaveToCaller()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logger = new FakeLogger<StationStateService>();

        Guid stationId;
        await using (var setup = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(setup, 1);
        }

        await using (var db = testDb.CreateContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            var svc = new StationStateService(db, time, logger);
            var res = await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), "tx", TestContext.Current.CancellationToken);
            Assert.True(res.IsSuccess);

            // Prima che il chiamante salvi e faccia commit, un altro contesto vede ancora Off.
            await using (var reader = testDb.CreateContext())
            {
                var current = await reader.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
                Assert.Equal(StationState.Off, current.CurrentState);
                Assert.Empty(await reader.StationStateEvents.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }

        await using (var verify = testDb.CreateContext())
        {
            var current = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, TestContext.Current.CancellationToken);
            Assert.Equal(StationState.Booting, current.CurrentState);
            Assert.Single(await verify.StationStateEvents.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_UnknownStation_ReturnsNotFound()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        await using var db = testDb.CreateContext();
        var svc = new StationStateService(db, time, new FakeLogger<StationStateService>());

        var res = await svc.ApplyAsync(Guid.CreateVersion7(), StationTrigger.AgentStarted, Actor.System, null, TestContext.Current.CancellationToken);

        Assert.False(res.IsSuccess);
        Assert.Null(res.State);
        Assert.Equal(StationTransitionError.StationNotFound, res.Error);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Apply_PersistentConcurrencyConflict_RetriesOnceThenReturnsConcurrencyConflictWithoutThrowing()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var logs = new FakeLogCollector();
        var logger = new FakeLogger<StationStateService>(logs);
        var ct = TestContext.Current.CancellationToken;

        Guid stationId;
        await using (var setup = testDb.CreateContext())
        {
            stationId = await TestData.AddStationAsync(setup, 1);
        }

        // Interceptor che avanza StateVersion su un altro contesto prima di ogni SaveChanges: forza due conflitti consecutivi.
        var bumpInterceptor = new ConcurrentVersionBumpInterceptor(testDb, stationId);
        var optionsBuilder = new DbContextOptionsBuilder<UnderdomeDbContext>();
        UnderdomeDbContextOptions.Configure(optionsBuilder, testDb.ConnectionString);
        optionsBuilder.AddInterceptors(bumpInterceptor);

        await using var db = new UnderdomeDbContext(optionsBuilder.Options);
        var svc = new StationStateService(db, time, logger);

        var res = await svc.ApplyAsync(stationId, StationTrigger.AgentStarted, Actor.Agent(stationId), null, ct);

        Assert.False(res.IsSuccess);
        Assert.Equal(StationTransitionError.ConcurrencyConflict, res.Error);
        Assert.Equal(2, bumpInterceptor.Attempts);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1202);

        await using var verify = testDb.CreateContext();
        var station = await verify.Stations.AsNoTracking().SingleAsync(s => s.Id == stationId, ct);
        Assert.Equal(StationState.Off, station.CurrentState);
        Assert.Empty(await verify.StationStateEvents.AsNoTracking().ToListAsync(ct));
    }

    private sealed class ConcurrentVersionBumpInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private readonly TestDatabase _testDb;
        private readonly Guid _stationId;

        public ConcurrentVersionBumpInterceptor(TestDatabase testDb, Guid stationId)
        {
            _testDb = testDb;
            _stationId = stationId;
        }

        public int Attempts { get; private set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            await using var other = _testDb.CreateContext();
            await other.Stations.Where(s => s.Id == _stationId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.StateVersion, s => s.StateVersion + 1), cancellationToken);
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
