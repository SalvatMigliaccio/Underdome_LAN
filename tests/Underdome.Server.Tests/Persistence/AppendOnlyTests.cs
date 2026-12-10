using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: CV-01, NF-06 - eventi e registro non si modificano ne' si cancellano, ne' via EF ne' via SQL (criterio 5).
public sealed class AppendOnlyTests : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private Guid _sessionEventId;
    private Guid _stateEventId;
    private Guid _auditId;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = _database.CreateContext();
        var stationId = await TestData.AddStationAsync(db, 1);
        var session = TestData.OpenSession(stationId);
        db.Sessions.Add(session);
        var sessionEvent = TestData.Event(session.Id, stationId, TestData.T0, sequence: 1);
        var stateEvent = new StationStateEvent
        {
            Id = Guid.CreateVersion7(),
            StationId = stationId,
            FromState = StationState.Off,
            ToState = StationState.Booting,
            Trigger = StationTrigger.AgentStarted,
            OccurredAt = TestData.T0,
            ActorType = ActorType.Agent,
            ActorId = stationId,
        };
        var audit = new AuditEntry { Id = Guid.CreateVersion7(), OccurredAt = TestData.T0, ActorType = ActorType.System, Action = "Test" };
        db.AddRange(sessionEvent, stateEvent, audit);
        await db.SaveChangesAsync();
        (_sessionEventId, _stateEventId, _auditId) = (sessionEvent.Id, stateEvent.Id, audit.Id);
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task EfUpdate_SessionEvent_Throws()
    {
        await using var db = _database.CreateContext();
        var entity = await db.SessionEvents.SingleAsync(e => e.Id == _sessionEventId, TestContext.Current.CancellationToken);
        entity.OccurredAt = entity.OccurredAt.AddMinutes(-10);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Contains("append-only", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task EfDelete_AuditEntry_Throws()
    {
        await using var db = _database.CreateContext();
        db.AuditEntries.Remove(await db.AuditEntries.SingleAsync(e => e.Id == _auditId, TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task EfUpdateAndDelete_StationStateEvent_Throw()
    {
        await using (var db = _database.CreateContext())
        {
            var entity = await db.StationStateEvents.SingleAsync(e => e.Id == _stateEventId, TestContext.Current.CancellationToken);
            entity.Reason = "modificato";
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        await using (var db = _database.CreateContext())
        {
            db.StationStateEvents.Remove(await db.StationStateEvents.SingleAsync(e => e.Id == _stateEventId, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("UPDATE SessionEvents SET OccurredAt = 0")]
    [InlineData("DELETE FROM SessionEvents")]
    [InlineData("UPDATE StationStateEvents SET Reason = 'x'")]
    [InlineData("DELETE FROM StationStateEvents")]
    [InlineData("UPDATE AuditEntries SET Action = 'x'")]
    [InlineData("DELETE FROM AuditEntries")]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task RawSql_UpdateOrDelete_IsAbortedByTrigger(string sql)
    {
        await using var db = _database.CreateContext();

        var ex = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql, TestContext.Current.CancellationToken));

        Assert.Contains("append-only", ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, await db.SessionEvents.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await db.StationStateEvents.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await db.AuditEntries.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task Insert_NewEvent_IsAllowed()
    {
        await using var db = _database.CreateContext();
        var existing = await db.SessionEvents.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        db.SessionEvents.Add(TestData.Event(existing.SessionId, existing.StationId, TestData.T0.AddMinutes(1), sequence: 2));

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, await db.SessionEvents.CountAsync(TestContext.Current.CancellationToken));
    }
}
