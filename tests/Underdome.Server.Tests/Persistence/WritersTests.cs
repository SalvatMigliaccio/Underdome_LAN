using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: NF-06, PN-05 - registro e avvisi scritti con ora del TimeProvider e dettagli JSON (piano 009, par. 5.8).
public sealed class WritersTests
{
    [Fact]
    [Trait("Req", "NF-06")]
    public async Task AuditWriter_WritesEntryWithActorAndDetails()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new FakeTimeProvider(TestData.T0);
        var operatorId = Guid.CreateVersion7();
        await using (var db = database.CreateContext())
        {
            await new AuditWriter(db, time).WriteAsync(
                Actor.Operator(operatorId), "SettingChanged", "Setting", "Billing.MinimumMinutes",
                new { OldValue = "30", NewValue = "45" }, TestContext.Current.CancellationToken);
        }

        await using (var db = database.CreateContext())
        {
            var entry = await db.AuditEntries.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(TestData.T0, entry.OccurredAt);
            Assert.Equal(ActorType.Operator, entry.ActorType);
            Assert.Equal(operatorId, entry.ActorId);
            Assert.Equal("SettingChanged", entry.Action);
            Assert.Equal("Setting", entry.TargetType);
            Assert.Equal("Billing.MinimumMinutes", entry.TargetId);
            Assert.Equal("""{"oldValue":"30","newValue":"45"}""", entry.DetailsJson);
        }
    }

    [Fact]
    [Trait("Req", "PN-05")]
    public async Task AlertWriter_RaisesUnacknowledgedAlert()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new FakeTimeProvider(TestData.T0);
        Guid stationId;
        await using (var db = database.CreateContext())
        {
            stationId = await TestData.AddStationAsync(db, 3);
            await new AlertWriter(db, time).RaiseAsync(AlertType.StationOffline, stationId, cancellationToken: TestContext.Current.CancellationToken);
        }

        await using (var db = database.CreateContext())
        {
            var alert = await db.Alerts.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(AlertType.StationOffline, alert.Type);
            Assert.Equal(stationId, alert.StationId);
            Assert.Equal(TestData.T0, alert.CreatedAt);
            Assert.Null(alert.AcknowledgedAt);
            Assert.Null(alert.DetailsJson);
        }
    }
}
