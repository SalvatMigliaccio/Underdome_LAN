using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-08 - Storico sessioni filtrabile per intervallo date locale, postazione, stato pagamento con paginazione (piano 018, criterio 5).
public sealed class SessionHistoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-08")]
    public async Task QuerySessions_FiltersAndPaginatesCorrectly_Over60Sessions()
    {
        var clock = new TimerTimeProvider(new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero));
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "HistOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid[] stationIds = [];
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            stationIds = await db.Stations.AsNoTracking()
                .OrderBy(s => s.Number)
                .Take(3)
                .Select(s => s.Id)
                .ToArrayAsync(Ct);

            // 60 sessioni: 5 giorni (2026-02-01..2026-02-05), 3 postazioni, 4 sessioni per (giorno, postazione).
            // Meta' Paid (indice pari), meta' Unpaid (indice dispari).
            for (var day = 0; day < 5; day++)
            {
                for (var st = 0; st < 3; st++)
                {
                    for (var slot = 0; slot < 4; slot++)
                    {
                        var opened = new DateTimeOffset(2026, 2, 1 + day, 10 + (slot * 2), st * 5, 0, TimeSpan.Zero);
                        var closed = opened.AddHours(1);
                        var status = slot % 2 == 0 ? PaymentStatus.Paid : PaymentStatus.Unpaid;
                        DailyReportTests.SeedClosedSession(db, stationIds[st], opened, closed, 300, status, 300);
                    }
                }
            }

            await db.SaveChangesAsync(Ct);
        });

        // 1. Tutte le 60 sessioni paginate a blocchi di 25: pagina 1 = 25, pagina 3 = 10, ordinamento OpenedAt DESC.
        using (var page1Res = await http.GetAsync("/api/sessions?page=1&pageSize=25", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, page1Res.StatusCode);
            var page1 = await JsonSerializer.DeserializeAsync<PagedSessionsView>(
                await page1Res.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(page1);
            Assert.Equal(60, page1.TotalCount);
            Assert.Equal(25, page1.Items.Count);
            Assert.Equal(1, page1.Page);
            Assert.Equal(25, page1.PageSize);
            for (var i = 1; i < page1.Items.Count; i++)
            {
                Assert.True(page1.Items[i - 1].OpenedAt >= page1.Items[i].OpenedAt);
            }
        }

        using (var page3Res = await http.GetAsync("/api/sessions?page=3&pageSize=25", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, page3Res.StatusCode);
            var page3 = await JsonSerializer.DeserializeAsync<PagedSessionsView>(
                await page3Res.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(page3);
            Assert.Equal(60, page3.TotalCount);
            Assert.Equal(10, page3.Items.Count);
        }

        // 2. Filtri combinati: giorni 2026-02-02..2026-02-04 (3 giorni) + stationIds[1] + paymentStatus=Unpaid -> 3 * 2 = 6 sessioni.
        using (var filteredRes = await http.GetAsync(
            $"/api/sessions?from=2026-02-02&to=2026-02-04&stationId={stationIds[1]:D}&paymentStatus=Unpaid&page=1&pageSize=4",
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, filteredRes.StatusCode);
            var filtered = await JsonSerializer.DeserializeAsync<PagedSessionsView>(
                await filteredRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(filtered);
            Assert.Equal(6, filtered.TotalCount);
            Assert.Equal(4, filtered.Items.Count);
            Assert.All(filtered.Items, item =>
            {
                Assert.Equal(stationIds[1], item.StationId);
                Assert.Equal(PaymentStatus.Unpaid, item.PaymentStatus);
            });
        }

        // 3. Validazioni query -> 400 BadRequest.
        using (var badRange = await http.GetAsync("/api/sessions?from=2026-02-05&to=2026-02-01", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badRange.StatusCode);
        }

        using (var badPageSize = await http.GetAsync("/api/sessions?pageSize=201", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badPageSize.StatusCode);
        }

        using (var badPayment = await http.GetAsync("/api/sessions?paymentStatus=Invalid", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badPayment.StatusCode);
        }
    }
}
