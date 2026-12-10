using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: TR-04 - orari salvati come tick UTC: tornano uguali in UTC e si ordinano in SQL (criterio 7).
public sealed class DateTimeStorageTests
{
    [Fact]
    [Trait("Req", "TR-04")]
    public async Task OffsetAndUtcTimes_RoundTripAsUtc_AndOrderInSql()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var rome = new DateTimeOffset(2026, 12, 10, 10, 30, 0, TimeSpan.FromHours(1)); // 09:30Z
        var utcLater = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);       // 10:00Z
        var utcEarlier = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);      // 09:00Z

        Guid sessionId;
        Guid stationId;
        await using (var db = database.CreateContext())
        {
            stationId = await TestData.AddStationAsync(db, 1);
            var session = TestData.OpenSession(stationId);
            db.Sessions.Add(session);
            sessionId = session.Id;
            // Inseriti in ordine diverso da quello temporale; nel testo "10:30+01:00" verrebbe dopo "10:00Z".
            db.SessionEvents.AddRange(
                TestData.Event(sessionId, stationId, utcLater),
                TestData.Event(sessionId, stationId, rome),
                TestData.Event(sessionId, stationId, utcEarlier));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = database.CreateContext())
        {
            var times = await db.SessionEvents
                .Where(e => e.SessionId == sessionId && e.OccurredAt >= utcEarlier)
                .OrderBy(e => e.OccurredAt)
                .Select(e => e.OccurredAt)
                .ToListAsync(TestContext.Current.CancellationToken);

            Assert.Equal([utcEarlier, rome, utcLater], times);
            Assert.All(times, t => Assert.Equal(TimeSpan.Zero, t.Offset));
            Assert.Equal(rome.UtcDateTime, times[1].UtcDateTime);
        }

        var raw = await SqliteTestHelpers.ScalarListAsync(database.FilePath, "SELECT typeof(OccurredAt) FROM SessionEvents");
        Assert.All(raw, t => Assert.Equal("integer", t));
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task WakeSchedule_LocalTime_IsStoredAsHourMinuteText()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using (var db = database.CreateContext())
        {
            db.WakeSchedules.Add(new WakeSchedule
            {
                Id = Guid.CreateVersion7(),
                StationIdsJson = "[]",
                LocalTime = new TimeOnly(7, 45),
                DaysOfWeek = 0b0111110,
                IsEnabled = true,
                LastFiredAt = null,
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(["07:45"], await SqliteTestHelpers.ScalarListAsync(database.FilePath, "SELECT LocalTime FROM WakeSchedules"));
        await using (var db = database.CreateContext())
        {
            var schedule = await db.WakeSchedules.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(new TimeOnly(7, 45), schedule.LocalTime);
            Assert.Null(schedule.LastFiredAt);
        }
    }
}
