using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: TR-04, TR-02 - vincoli del database: una sessione aperta e una richiesta in attesa per postazione,
// eventi di sessione idempotenti per Id e per (StationId, AgentSequence) (criterio 6).
public sealed class ConstraintTests : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private Guid _stationId;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = _database.CreateContext();
        _stationId = await TestData.AddStationAsync(db, 1);
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    [Trait("Req", "TR-02")]
    public async Task TwoOpenSessions_SameStation_AreRejected()
    {
        await using var db = _database.CreateContext();
        db.Sessions.Add(TestData.OpenSession(_stationId));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.Sessions.Add(TestData.OpenSession(_stationId));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public async Task OpenSession_AfterClosedOne_IsAccepted()
    {
        await using var db = _database.CreateContext();
        var closed = TestData.OpenSession(_stationId);
        closed.Status = SessionStatus.Closed;
        db.Sessions.AddRange(closed, TestData.OpenSession(_stationId));

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, await db.Sessions.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task TwoPendingAccessRequests_SameStation_AreRejected()
    {
        await using var db = _database.CreateContext();
        db.AccessRequests.Add(Request(AccessRequestStatus.Expired));
        db.AccessRequests.Add(Request(AccessRequestStatus.Pending));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.AccessRequests.Add(Request(AccessRequestStatus.Pending));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task SessionEvent_RepeatedId_IsRejected()
    {
        var sessionId = await AddSessionAsync();
        var first = TestData.Event(sessionId, _stationId, TestData.T0);
        await using (var db = _database.CreateContext())
        {
            db.SessionEvents.Add(first);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = _database.CreateContext())
        {
            var repeated = TestData.Event(sessionId, _stationId, TestData.T0.AddMinutes(1));
            repeated.Id = first.Id;
            db.SessionEvents.Add(repeated);

            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task SessionEvent_RepeatedAgentSequence_IsRejected()
    {
        var sessionId = await AddSessionAsync();
        await using var db = _database.CreateContext();
        db.SessionEvents.Add(TestData.Event(sessionId, _stationId, TestData.T0, sequence: 42));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.SessionEvents.Add(TestData.Event(sessionId, _stationId, TestData.T0.AddMinutes(1), sequence: 42));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task SessionEvents_WithoutAgentSequence_AreAccepted()
    {
        var sessionId = await AddSessionAsync();
        await using var db = _database.CreateContext();
        db.SessionEvents.AddRange(
            TestData.Event(sessionId, _stationId, TestData.T0),
            TestData.Event(sessionId, _stationId, TestData.T0.AddMinutes(1)));

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, await db.SessionEvents.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "D-01")]
    public async Task TwoStations_SameNumber_AreRejected()
    {
        await using var db = _database.CreateContext();

        await Assert.ThrowsAsync<DbUpdateException>(() => TestData.AddStationAsync(db, 1));
    }

    private AccessRequest Request(AccessRequestStatus status) => new()
    {
        Id = Guid.CreateVersion7(),
        StationId = _stationId,
        RequestedAt = TestData.T0,
        ExpiresAt = TestData.T0.AddMinutes(5),
        Status = status,
    };

    private async Task<Guid> AddSessionAsync()
    {
        await using var db = _database.CreateContext();
        var session = TestData.OpenSession(_stationId);
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return session.Id;
    }
}
