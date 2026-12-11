using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Domain.Sessions;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Tests.Panel;

// Req: PN-07, TR-02 - Resoconto giornaliero nel fuso Europe/Rome (mezzanotte UTC vs locale, DST 23h/25h, insoluti di ieri, zero double/float) (piano 018, criteri 4 e 7).
public sealed class DailyReportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-07")]
    [Trait("Req", "TR-02")]
    public async Task DailyReport_RespectsEuropeRomeBoundaries_AndIncludesPriorDayUnpaid()
    {
        // Data locale: 2026-01-15 in Europe/Rome (CET = UTC+1) -> [2026-01-14T23:00:00Z, 2026-01-15T23:00:00Z).
        var nowUtc = new DateTimeOffset(2026, 1, 15, 18, 0, 0, TimeSpan.Zero);
        var clock = new TimerTimeProvider(nowUtc);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "ReportOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid station1Id = Guid.Empty;
        Guid station2Id = Guid.Empty;
        Guid yesterdayUnpaidId = Guid.Empty;

        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var stations = await db.Stations.AsNoTracking().OrderBy(s => s.Number).ToListAsync(Ct);
            station1Id = stations[0].Id; // PC 1 (300 c/h)
            station2Id = stations[1].Id; // PC 2 (300 c/h)

            // 1. Sessione di IERI (chiusa alle 22:59:59Z = 23:59:59 Rome del 14/01), NON pagata -> fuori dal giorno 15/01, ma in UnpaidSessions!
            yesterdayUnpaidId = SeedClosedSession(
                db,
                station1Id,
                openedAt: new DateTimeOffset(2026, 1, 14, 21, 59, 59, TimeSpan.Zero),
                closedAt: new DateTimeOffset(2026, 1, 14, 22, 59, 59, TimeSpan.Zero),
                rateCentsPerHour: 300,
                paymentStatus: PaymentStatus.Unpaid,
                amountCents: 300);

            // 2. Sessione di OGGI a cavallo mezzanotte UTC (chiusa alle 2026-01-14T23:05:00Z = 2026-01-15 00:05:00 Rome), PAGATA (60 min -> 300 c).
            SeedClosedSession(
                db,
                station1Id,
                openedAt: new DateTimeOffset(2026, 1, 14, 22, 5, 0, TimeSpan.Zero),
                closedAt: new DateTimeOffset(2026, 1, 14, 23, 5, 0, TimeSpan.Zero),
                rateCentsPerHour: 300,
                paymentStatus: PaymentStatus.Paid,
                amountCents: 300);

            // 3. Sessione di OGGI (chiusa alle 2026-01-15T22:55:00Z = 2026-01-15 23:55:00 Rome), PAGATA (100 min -> 500 c) su PC 2.
            SeedClosedSession(
                db,
                station2Id,
                openedAt: new DateTimeOffset(2026, 1, 15, 21, 15, 0, TimeSpan.Zero),
                closedAt: new DateTimeOffset(2026, 1, 15, 22, 55, 0, TimeSpan.Zero),
                rateCentsPerHour: 300,
                paymentStatus: PaymentStatus.Paid,
                amountCents: 500);

            // 4. Sessione di DOMANI (chiusa alle 2026-01-15T23:00:00Z = 2026-01-16 00:00:00 Rome), PAGATA -> NON nel 15/01.
            SeedClosedSession(
                db,
                station2Id,
                openedAt: new DateTimeOffset(2026, 1, 15, 22, 0, 0, TimeSpan.Zero),
                closedAt: new DateTimeOffset(2026, 1, 15, 23, 0, 0, TimeSpan.Zero),
                rateCentsPerHour: 300,
                paymentStatus: PaymentStatus.Paid,
                amountCents: 300);

            // 5. Sessione attualmente Open.
            var openSession = new Session
            {
                Id = Guid.CreateVersion7(nowUtc),
                StationId = station1Id,
                OpenedAt = nowUtc.AddMinutes(-15),
                OpenedVia = SessionOpenedVia.Panel,
                RateCentsPerHourSnapshot = 300,
                MinimumMinutesSnapshot = 30,
                Status = SessionStatus.Open,
                PaymentStatus = PaymentStatus.Unpaid,
            };
            db.Sessions.Add(openSession);
            db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(nowUtc),
                SessionId = openSession.Id,
                StationId = station1Id,
                Type = SessionEventType.Opened,
                OccurredAt = openSession.OpenedAt,
                Source = SessionEventSource.Server,
                RecordedAt = openSession.OpenedAt,
            });

            await db.SaveChangesAsync(Ct);
        });

        using var res = await http.GetAsync("/api/reports/daily?date=2026-01-15", Ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var report = await JsonSerializer.DeserializeAsync<DailyReportView>(
            await res.Content.ReadAsStreamAsync(Ct),
            JsonDefaults.Options,
            Ct);
        Assert.NotNull(report);
        Assert.Equal(new DateOnly(2026, 1, 15), report.Date);
        Assert.Equal(2, report.TotalClosedSessions);
        Assert.Equal(2, report.PaidSessionsCount);
        Assert.Equal(0, report.UnpaidSessionsCount);
        Assert.Equal(1, report.OpenSessionsCount);
        Assert.Equal(800, report.PaidTotalCents);
        Assert.Equal(0, report.UnpaidTotalCents);
        Assert.Equal(800, report.GrandTotalCents);

        Assert.Equal(2, report.ByStation.Count);
        Assert.Equal(1, report.ByStation[0].StationNumber);
        Assert.Equal(1, report.ByStation[0].SessionsCount);
        Assert.Equal(3600, report.ByStation[0].EffectiveSeconds);
        Assert.Equal(300, report.ByStation[0].TotalCents);

        Assert.Equal(2, report.ByStation[1].StationNumber);
        Assert.Equal(1, report.ByStation[1].SessionsCount);
        Assert.Equal(6000, report.ByStation[1].EffectiveSeconds);
        Assert.Equal(500, report.ByStation[1].TotalCents);

        // Sessione non pagata di ieri inclusa in UnpaidSessions!
        var unpaid = Assert.Single(report.UnpaidSessions);
        Assert.Equal(yesterdayUnpaidId, unpaid.SessionId);
        Assert.Equal(300, unpaid.AmountCents);
        Assert.Equal(PaymentStatus.Unpaid, unpaid.PaymentStatus);
    }

    [Fact]
    [Trait("Req", "PN-07")]
    public async Task DailyReport_DstSpringForwardAndFallBackDays_RespectLocal23hAnd25hBoundaries()
    {
        // 2026-03-29 (cambio ora legale in Europe/Rome: 23 ore, [2026-03-28T23:00:00Z, 2026-03-29T22:00:00Z)).
        // 2026-10-25 (ritorno ora solare in Europe/Rome: 25 ore, [2026-10-24T22:00:00Z, 2026-10-25T23:00:00Z)).
        var clock = new TimerTimeProvider(new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero));
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "DstOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var station1Id = await db.Stations.AsNoTracking().Where(s => s.Number == 1).Select(s => s.Id).SingleAsync(Ct);

            // Spring forward: 2026-03-29T21:55:00Z = 2026-03-29 23:55:00 CEST (dentro 2026-03-29).
            SeedClosedSession(
                db,
                station1Id,
                new DateTimeOffset(2026, 3, 29, 20, 55, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 3, 29, 21, 55, 0, TimeSpan.Zero),
                300,
                PaymentStatus.Paid,
                300);

            // Spring forward: 2026-03-29T22:05:00Z = 2026-03-30 00:05:00 CEST (gia' 2026-03-30!).
            SeedClosedSession(
                db,
                station1Id,
                new DateTimeOffset(2026, 3, 29, 21, 5, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 3, 29, 22, 5, 0, TimeSpan.Zero),
                300,
                PaymentStatus.Paid,
                300);

            // Fall back: 2026-10-24T22:05:00Z = 2026-10-25 00:05:00 CEST (dentro 2026-10-25).
            SeedClosedSession(
                db,
                station1Id,
                new DateTimeOffset(2026, 10, 24, 21, 5, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 10, 24, 22, 5, 0, TimeSpan.Zero),
                300,
                PaymentStatus.Paid,
                300);

            // Fall back: 2026-10-25T22:55:00Z = 2026-10-25 23:55:00 CET (ancora 2026-10-25, 25a ora!).
            SeedClosedSession(
                db,
                station1Id,
                new DateTimeOffset(2026, 10, 25, 21, 55, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 10, 25, 22, 55, 0, TimeSpan.Zero),
                300,
                PaymentStatus.Paid,
                300);

            await db.SaveChangesAsync(Ct);
        });

        using (var springRes = await http.GetAsync("/api/reports/daily?date=2026-03-29", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, springRes.StatusCode);
            var report = await JsonSerializer.DeserializeAsync<DailyReportView>(
                await springRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(report);
            Assert.Equal(1, report.TotalClosedSessions);
            Assert.Equal(300, report.GrandTotalCents);
        }

        using (var fallRes = await http.GetAsync("/api/reports/daily?date=2026-10-25", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, fallRes.StatusCode);
            var report = await JsonSerializer.DeserializeAsync<DailyReportView>(
                await fallRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(report);
            Assert.Equal(2, report.TotalClosedSessions);
            Assert.Equal(600, report.GrandTotalCents);
        }

        // Parametro date non valido -> 400.
        using var badDate = await http.GetAsync("/api/reports/daily?date=not-a-date", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public void BillingAndReportDtos_UseNoDoubleOrFloat()
    {
        Type[] typesToCheck =
        [
            typeof(BillView),
            typeof(DailyReportView),
            typeof(StationDailySummaryView),
            typeof(SessionSummaryView),
            typeof(SessionDetailView),
            typeof(SessionCsvRow),
            typeof(SessionReportsService),
            typeof(SessionCsvExporter),
        ];

        var violations = new List<string>();
        foreach (var type in typesToCheck)
        {
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (IsFloatingPoint(prop.PropertyType))
                {
                    violations.Add($"{type.Name}.{prop.Name}: {prop.PropertyType.Name}");
                }
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (IsFloatingPoint(field.FieldType))
                {
                    violations.Add($"{type.Name}.{field.Name}: {field.FieldType.Name}");
                }
            }
        }

        Assert.Empty(violations);
    }

    private static bool IsFloatingPoint(Type t)
    {
        var underlying = Nullable.GetUnderlyingType(t) ?? t;
        return underlying == typeof(double) || underlying == typeof(float);
    }

    internal static Guid SeedClosedSession(
        UnderdomeDbContext db,
        Guid stationId,
        DateTimeOffset openedAt,
        DateTimeOffset closedAt,
        long rateCentsPerHour,
        PaymentStatus paymentStatus,
        long amountCents)
    {
        var sessionId = Guid.CreateVersion7(openedAt);
        db.Sessions.Add(new Session
        {
            Id = sessionId,
            StationId = stationId,
            OpenedAt = openedAt,
            OpenedVia = SessionOpenedVia.Panel,
            RateCentsPerHourSnapshot = rateCentsPerHour,
            MinimumMinutesSnapshot = 30,
            Status = SessionStatus.Closed,
            ClosedAt = closedAt,
            AmountCents = amountCents,
            PaymentStatus = paymentStatus,
            PaidAt = paymentStatus == PaymentStatus.Paid ? closedAt : null,
        });

        db.SessionEvents.AddRange(
            new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(openedAt),
                SessionId = sessionId,
                StationId = stationId,
                Type = SessionEventType.Opened,
                OccurredAt = openedAt,
                Source = SessionEventSource.Server,
                RecordedAt = openedAt,
            },
            new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(openedAt.AddMilliseconds(1)),
                SessionId = sessionId,
                StationId = stationId,
                Type = SessionEventType.FirstGameStarted,
                OccurredAt = openedAt,
                Source = SessionEventSource.Agent,
                RecordedAt = openedAt,
            },
            new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(closedAt),
                SessionId = sessionId,
                StationId = stationId,
                Type = SessionEventType.Closed,
                OccurredAt = closedAt,
                Source = SessionEventSource.Server,
                RecordedAt = closedAt,
            });

        return sessionId;
    }
}
