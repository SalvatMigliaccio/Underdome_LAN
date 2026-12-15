using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Sessions;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;
using EntitySessionEvent = Underdome.Server.Persistence.Entities.SessionEvent;

namespace Underdome.Server.Tests.Panel;

// Req: PN-03, PN-05, PN-06, PN-07, PN-08, PN-09, PN-14, TR-02, TR-03, TR-05, TR-06, SC-13, SC-14, D-08, D-19, NF-06
// Verifica indipendente QA (piano 018): auth/CSRF su tutte le rotte 018, settle paid=true, edge case adjust (reason/newStart/newEnd/override=0/limiti),
// resolve-gap (multi-gap, isolamento cross-sessione, evento non-gap), daily report default Europe/Rome e aggregazione multi-sessione,
// storico sessioni confini Europe/Rome e validazioni, export CSV default 30gg / limite 366gg / CRLF / formula injection.
public sealed class QaPanelSessionsReportsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, string?> LongAgentTimeouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agents:HubClientTimeoutSeconds"] = "3600",
        ["Agents:OfflineAfterSeconds"] = "3600",
        ["Agents:PresenceCheckSeconds"] = "3600",
    };

    [Fact]
    [Trait("Req", "SC-14")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "PN-14")]
    public async Task AnonymousAndAgentToken_AreRejectedWith401_OnAll018Endpoints()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        var stationId = enrolled.StationId;
        var sessionId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var getRoutes = new[]
        {
            "/api/reports/daily",
            "/api/sessions",
            "/api/sessions/export.csv",
            $"/api/sessions/{sessionId:D}",
        };

        var postRoutes = new[]
        {
            $"/api/stations/{stationId:D}/sessions",
            $"/api/sessions/{sessionId:D}/end",
            $"/api/sessions/{sessionId:D}/settle",
            $"/api/sessions/{sessionId:D}/pay",
            $"/api/sessions/{sessionId:D}/pause",
            $"/api/sessions/{sessionId:D}/resume",
            $"/api/sessions/{sessionId:D}/adjust",
            $"/api/sessions/{sessionId:D}/gaps/{eventId:D}/resolve",
        };

        // 1. Client anonimo -> 401 su tutte le 12 rotte di 018.
        using (var anon = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false))
        {
            foreach (var route in getRoutes)
            {
                using var res = await anon.GetAsync(route, Ct);
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }

            foreach (var route in postRoutes)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, route);
                using var res = await anon.SendAsync(req, Ct);
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }
        }

        // 2. Client con token Bearer di un agente -> 401 su tutte le 12 rotte di 018.
        using (var agentHttp = PanelAuthTestHost.CreateHttpsClient(factory, handleCookies: false))
        {
            agentHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Token);

            foreach (var route in getRoutes)
            {
                using var res = await agentHttp.GetAsync(route, Ct);
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }

            foreach (var route in postRoutes)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, route);
                using var res = await agentHttp.SendAsync(req, Ct);
                Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            }
        }
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task All018Mutations_WithoutCsrfOrWithWrongCsrf_Return403()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "Csrf018Op", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var stationId = await PanelAuthTestHost.WithDbAsync(factory, db => db.Stations.Select(s => s.Id).FirstAsync(Ct));
        var sessionId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var postRoutes = new[]
        {
            $"/api/stations/{stationId:D}/sessions",
            $"/api/sessions/{sessionId:D}/end",
            $"/api/sessions/{sessionId:D}/settle",
            $"/api/sessions/{sessionId:D}/pay",
            $"/api/sessions/{sessionId:D}/pause",
            $"/api/sessions/{sessionId:D}/resume",
            $"/api/sessions/{sessionId:D}/adjust",
            $"/api/sessions/{sessionId:D}/gaps/{eventId:D}/resolve",
        };

        foreach (var route in postRoutes)
        {
            // Senza header CSRF -> 403.
            using (var reqNoCsrf = new HttpRequestMessage(HttpMethod.Post, route))
            using (var resNoCsrf = await http.SendAsync(reqNoCsrf, Ct))
            {
                Assert.Equal(HttpStatusCode.Forbidden, resNoCsrf.StatusCode);
            }

            // Con header CSRF errato -> 403.
            using (var reqBadCsrf = FakePanelClient.PostWithCsrf(route, "invalid-csrf-token"))
            using (var resBadCsrf = await http.SendAsync(reqBadCsrf, Ct))
            {
                Assert.Equal(HttpStatusCode.Forbidden, resBadCsrf.StatusCode);
            }
        }
    }

    [Fact]
    [Trait("Req", "PN-06")]
    [Trait("Req", "D-19")]
    [Trait("Req", "TR-02")]
    public async Task SettleBill_WithPaidTrue_MarksPaidAndEmitsBeginCleanup()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "SettlePaidOp", "123456", OperatorRole.Operator);
        await SessionEndpointsTests.SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var (stationId, agent) = await SessionEndpointsTests.PrepareReadyStationAsync(factory, 1, clock);
        await using var agentGuard = agent;

        Guid sessionId;
        using (var openRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/sessions", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await openRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        await agent.ReportEventsAsync(new AgentEvent(
            Guid.CreateVersion7(clock.GetUtcNow()),
            4,
            AgentEventType.FirstGameStarted,
            clock.GetUtcNow(),
            new GamePayload(sessionId, CatalogSeed.DefaultGameId, "game.exe")));
        clock.Advance(TimeSpan.FromMinutes(30));

        using (var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/end", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        }

        using (var settleRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/settle", csrf, new { paid = true }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, settleRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await settleRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(150, bill.AmountCents);
            Assert.Equal(PaymentStatus.Paid, bill.PaymentStatus);
        }

        var cleanupCmd = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Commands.AsNoTracking()
                .SingleOrDefaultAsync(c => c.StationId == stationId && c.Type == CommandType.BeginCleanup, Ct));
        Assert.NotNull(cleanupCmd);

        using (var detailRes = await http.GetAsync($"/api/sessions/{sessionId:D}", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
            var detail = await JsonSerializer.DeserializeAsync<SessionDetailView>(
                await detailRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(detail);
            Assert.Equal(op.Id, detail.PaidBy);
            Assert.Equal(op.Name, detail.PaidByName);
            Assert.NotNull(detail.PaidAt);
        }

        // /pay su sessione gia' pagata al settle -> 409 Conflict.
        using var payAgain = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/pay", csrf),
            Ct);
        Assert.Equal(HttpStatusCode.Conflict, payAgain.StatusCode);
    }

    [Fact]
    [Trait("Req", "PN-09")]
    [Trait("Req", "NF-06")]
    [Trait("Req", "TR-02")]
    public async Task AdjustSession_ValidatesBoundaries_RecalculatesNewEnd_AndAllowsZeroOverride()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "AdjEdgeOp", "123456", OperatorRole.Operator);
        await SessionEndpointsTests.SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var (stationId, agent) = await SessionEndpointsTests.PrepareReadyStationAsync(factory, 1, clock);
        await using var agentGuard = agent;

        Guid sessionId;
        using (var openRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/sessions", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await openRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        var gameStart = clock.GetUtcNow();
        await agent.ReportEventsAsync(new AgentEvent(
            Guid.CreateVersion7(gameStart),
            4,
            AgentEventType.FirstGameStarted,
            gameStart,
            new GamePayload(sessionId, CatalogSeed.DefaultGameId, "cs2.exe")));
        clock.Advance(TimeSpan.FromMinutes(60));

        using (var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/end", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        }

        // 1. Prove negative di validazione -> 400.
        object[] invalidBodies =
        [
            new { amountOverrideCents = 200 }, // reason mancante
            new { reason = "   ", amountOverrideCents = 200 }, // solo spazi
            new { reason = "ab", amountOverrideCents = 200 }, // < 3 caratteri
            new { reason = new string('x', 301), amountOverrideCents = 200 }, // > 300 caratteri
            new { reason = "Override negativo", amountOverrideCents = -1 },
            new { reason = "Override oltre limite", amountOverrideCents = 100_000_001L },
            new { reason = "Conflitto clear e override", amountOverrideCents = 100, clearAmountOverride = true },
            new { reason = "Intervallo invertito", newStart = gameStart.AddMinutes(30), newEnd = gameStart.AddMinutes(10) },
        ];

        foreach (var body in invalidBodies)
        {
            using var res = await http.SendAsync(
                FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, body),
                Ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 2. Sessione inesistente -> 404.
        using (var missingRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{Guid.NewGuid():D}/adjust", csrf, new { reason = "Motivo valido", amountOverrideCents = 150 }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
        }

        // 3. Rettifica orario di fine (newEnd = gameStart + 40 min -> 200 c su PC 1, IsOverridden = false).
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var newEndRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf(
                $"/api/sessions/{sessionId:D}/adjust",
                csrf,
                new { reason = "Chiusura dimenticata 20 min", newEnd = gameStart.AddMinutes(40) }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, newEndRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await newEndRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(2400, bill.EffectiveSeconds);
            Assert.Equal(200, bill.AmountCents);
            Assert.False(bill.IsOverridden);
        }

        // 4. Rettifica con amountOverrideCents = 0 (omaggio totale) -> 200 OK, 0 c, IsOverridden = true.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var zeroRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf(
                $"/api/sessions/{sessionId:D}/adjust",
                csrf,
                new { reason = "Omaggio cliente", amountOverrideCents = 0 }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, zeroRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await zeroRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(0, bill.AmountCents);
            Assert.True(bill.IsOverridden);
        }

        var sessionRow = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct));
        Assert.Equal(0, sessionRow.AmountCents);
    }

    [Fact]
    [Trait("Req", "TR-06")]
    [Trait("Req", "PN-05")]
    [Trait("Req", "NF-06")]
    public async Task ResolveGap_HandlesMultipleGaps_RejectsCrossSessionAndNonGapEvents()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "MultiGapOp", "123456", OperatorRole.Operator);
        await SessionEndpointsTests.SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await using var panelHub = await FakePanelClient.ConnectAsync(factory, cookieHeader);

        var (station1Id, agent1) = await SessionEndpointsTests.PrepareReadyStationAsync(factory, 1, clock);
        await using var agent1Guard = agent1;
        var (station2Id, agent2) = await SessionEndpointsTests.PrepareReadyStationAsync(factory, 2, clock);
        await using var agent2Guard = agent2;

        // Apri sessione A (PC 1) e sessione B (PC 2).
        Guid sessionA;
        using (var openA = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{station1Id:D}/sessions", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.Created, openA.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await openA.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            sessionA = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        Guid sessionB;
        using (var openB = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/stations/{station2Id:D}/sessions", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.Created, openB.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await openB.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            sessionB = doc.RootElement.GetProperty("sessionId").GetGuid();
        }

        var gameStart = clock.GetUtcNow();
        await agent1.ReportEventsAsync(new AgentEvent(
            Guid.CreateVersion7(gameStart),
            4,
            AgentEventType.FirstGameStarted,
            gameStart,
            new GamePayload(sessionA, CatalogSeed.DefaultGameId, "valorant.exe")));

        // Due buchi da 10 minuti ciascuno su sessione A (totale 60 min: senza buchi = 40 min = 200 c).
        clock.Advance(TimeSpan.FromMinutes(20));
        var gap1Id = Guid.CreateVersion7(clock.GetUtcNow());
        await agent1.ReportEventsAsync(new AgentEvent(
            gap1Id,
            5,
            AgentEventType.GapDetected,
            clock.GetUtcNow(),
            new GapPayload(sessionA, gameStart.AddMinutes(10), gameStart.AddMinutes(20))));

        clock.Advance(TimeSpan.FromMinutes(20));
        var gap2Id = Guid.CreateVersion7(clock.GetUtcNow());
        await agent1.ReportEventsAsync(new AgentEvent(
            gap2Id,
            6,
            AgentEventType.GapDetected,
            clock.GetUtcNow(),
            new GapPayload(sessionA, gameStart.AddMinutes(30), gameStart.AddMinutes(40))));

        clock.Advance(TimeSpan.FromMinutes(20));
        using (var endA = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/sessions/{sessionA:D}/end", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endA.StatusCode);
        }

        var openedEventIdA = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.SessionEvents.AsNoTracking()
                .Where(e => e.SessionId == sessionA && e.Type == SessionEventType.Opened)
                .Select(e => e.Id)
                .SingleAsync(Ct));

        // 1. Cross-session: eventId di sessionA usato su sessionB -> 404.
        using (var crossRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionB:D}/gaps/{gap1Id:D}/resolve", csrf, new { billable = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossRes.StatusCode);
        }

        // 2. EventId della stessa sessione ma di tipo Opened (non GapDetected) -> 404.
        using (var wrongTypeRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionA:D}/gaps/{openedEventIdA:D}/resolve", csrf, new { billable = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, wrongTypeRes.StatusCode);
        }

        // 3. Body senza billable -> 400.
        using (var missingBodyRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionA:D}/gaps/{gap1Id:D}/resolve", csrf, new { }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingBodyRes.StatusCode);
        }

        // 4. Risolvi solo il primo buco -> UnresolvedGaps = 1, alert SessionGap ancora aperti!
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var res1 = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionA:D}/gaps/{gap1Id:D}/resolve", csrf, new { billable = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await res1.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(1, bill.UnresolvedGaps);
            Assert.Equal(250, bill.AmountCents); // 50 min su PC 1 (300 c/h) = 250 c
        }

        var openAlertsAfterFirst = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking()
                .CountAsync(a => a.SessionId == sessionA && a.Type == AlertType.SessionGap && a.AcknowledgedAt == null, Ct));
        Assert.True(openAlertsAfterFirst > 0);

        // 5. Risolvi il secondo buco -> UnresolvedGaps = 0, tutti gli alert SessionGap chiusi e notificati su hub.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var res2 = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionA:D}/gaps/{gap2Id:D}/resolve", csrf, new { billable = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await res2.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(0, bill.UnresolvedGaps);
            Assert.Equal(200, bill.AmountCents); // 40 min su PC 1 (300 c/h) = 200 c
        }

        var openAlertsAfterSecond = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking()
                .CountAsync(a => a.SessionId == sessionA && a.Type == AlertType.SessionGap && a.AcknowledgedAt == null, Ct));
        Assert.Equal(0, openAlertsAfterSecond);

        await TimerTimeProvider.WaitUntilAsync(
            () => panelHub.AlertsAcknowledged.Count >= openAlertsAfterFirst,
            "notifiche AlertAcknowledged dopo risoluzione di tutti i buchi");
    }

    [Fact]
    [Trait("Req", "PN-07")]
    [Trait("Req", "TR-02")]
    public async Task DailyReport_DefaultDateUsesEuropeRome_AndAggregatesMultipleSessionsPerStation()
    {
        // 2026-01-15T23:30:00Z = 2026-01-16 00:30:00 in Europe/Rome -> default date deve essere 2026-01-16!
        var clock = new TimerTimeProvider(new DateTimeOffset(2026, 1, 15, 23, 30, 0, TimeSpan.Zero));
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "DailyQaOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid oldUnpaidId = Guid.Empty;
        Guid todayUnpaidId = Guid.Empty;

        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var pc1 = await db.Stations.AsNoTracking().SingleAsync(s => s.Number == 1, Ct);

            // Insoluto di 2 giorni prima (2026-01-14).
            oldUnpaidId = DailyReportTests.SeedClosedSession(
                db,
                pc1.Id,
                new DateTimeOffset(2026, 1, 14, 14, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 14, 15, 0, 0, TimeSpan.Zero),
                300,
                PaymentStatus.Unpaid,
                300);

            // Due sessioni chiuse su PC 1 il 2026-01-16 Rome (una Paid 30m=150c, una Unpaid 60m=300c).
            DailyReportTests.SeedClosedSession(
                db,
                pc1.Id,
                new DateTimeOffset(2026, 1, 15, 22, 35, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 15, 23, 5, 0, TimeSpan.Zero), // 2026-01-16 00:05 Rome
                300,
                PaymentStatus.Paid,
                150);

            todayUnpaidId = DailyReportTests.SeedClosedSession(
                db,
                pc1.Id,
                new DateTimeOffset(2026, 1, 15, 22, 20, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 15, 23, 20, 0, TimeSpan.Zero), // 2026-01-16 00:20 Rome
                300,
                PaymentStatus.Unpaid,
                300);

            await db.SaveChangesAsync(Ct);
        });

        using (var res = await http.GetAsync("/api/reports/daily", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var report = await JsonSerializer.DeserializeAsync<DailyReportView>(
                await res.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(report);
            Assert.Equal(new DateOnly(2026, 1, 16), report.Date);
            Assert.Equal(2, report.TotalClosedSessions);
            Assert.Equal(1, report.PaidSessionsCount);
            Assert.Equal(1, report.UnpaidSessionsCount);
            Assert.Equal(150, report.PaidTotalCents);
            Assert.Equal(300, report.UnpaidTotalCents);
            Assert.Equal(450, report.GrandTotalCents);

            var st = Assert.Single(report.ByStation);
            Assert.Equal(1, st.StationNumber);
            Assert.Equal(2, st.SessionsCount);
            Assert.Equal(5400, st.EffectiveSeconds);
            Assert.Equal(5400, st.BilledSeconds);
            Assert.Equal(450, st.TotalCents);

            Assert.Equal(2, report.UnpaidSessions.Count);
            Assert.Contains(report.UnpaidSessions, b => b.SessionId == oldUnpaidId);
            Assert.Contains(report.UnpaidSessions, b => b.SessionId == todayUnpaidId);
        }

        // Date malformate -> 400.
        foreach (var bad in new[] { "2026-13-01", "15-01-2026", "2026/01/15" })
        {
            using var badRes = await http.GetAsync($"/api/reports/daily?date={bad}", Ct);
            Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-08")]
    public async Task QuerySessions_RespectsEuropeRomeDateBoundaries_Defaults_AndValidationErrors()
    {
        var clock = new TimerTimeProvider(new DateTimeOffset(2026, 1, 16, 12, 0, 0, TimeSpan.Zero));
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "HistQaOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid midnightRomeSessionId = Guid.Empty;
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var pc1 = await db.Stations.AsNoTracking().SingleAsync(s => s.Number == 1, Ct);
            // Aperta alle 2026-01-14T23:05:00Z = 2026-01-15 00:05:00 Europe/Rome.
            midnightRomeSessionId = DailyReportTests.SeedClosedSession(
                db,
                pc1.Id,
                new DateTimeOffset(2026, 1, 14, 23, 5, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 1, 15, 0, 5, 0, TimeSpan.Zero),
                300,
                PaymentStatus.Paid,
                300);
            await db.SaveChangesAsync(Ct);
        });

        // 1. Confini locali Europe/Rome: presente il 2026-01-15, assente il 2026-01-14.
        using (var day14Res = await http.GetAsync("/api/sessions?from=2026-01-14&to=2026-01-14", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, day14Res.StatusCode);
            var day14 = await JsonSerializer.DeserializeAsync<PagedSessionsView>(
                await day14Res.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(day14);
            Assert.Equal(0, day14.TotalCount);
        }

        using (var day15Res = await http.GetAsync("/api/sessions?from=2026-01-15&to=2026-01-15", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, day15Res.StatusCode);
            var day15 = await JsonSerializer.DeserializeAsync<PagedSessionsView>(
                await day15Res.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(day15);
            Assert.Equal(1, day15.TotalCount);
            Assert.Equal(1, day15.Page);
            Assert.Equal(50, day15.PageSize);
            Assert.Equal(midnightRomeSessionId, Assert.Single(day15.Items).SessionId);
        }

        // 2. Pagina oltre il totale -> items vuoti, totalCount preservato.
        using (var page10Res = await http.GetAsync("/api/sessions?page=10&pageSize=20", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, page10Res.StatusCode);
            var page10 = await JsonSerializer.DeserializeAsync<PagedSessionsView>(
                await page10Res.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(page10);
            Assert.Equal(1, page10.TotalCount);
            Assert.Empty(page10.Items);
        }

        // 3. Validazioni 400.
        var badQueries = new[]
        {
            "/api/sessions?page=0",
            "/api/sessions?page=-2",
            "/api/sessions?pageSize=0",
            "/api/sessions?pageSize=201",
            "/api/sessions?from=bad-date",
            "/api/sessions?to=bad-date",
            "/api/sessions?from=2026-01-20&to=2026-01-10",
            "/api/sessions?paymentStatus=Pending",
        };
        foreach (var q in badQueries)
        {
            using var res = await http.GetAsync(q, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "PN-08")]
    [Trait("Req", "TR-02")]
    public async Task ExportCsv_DefaultRange_Max366Days_CrlfAndFormulaInjectionOverHttp()
    {
        // 2026-04-10 12:00 UTC (14:00 CEST) -> default ultimi 30 giorni = 2026-03-12..2026-04-10.
        var clock = new TimerTimeProvider(new DateTimeOffset(2026, 4, 10, 12, 0, 0, TimeSpan.Zero));
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "CsvQaOp", "123456", OperatorRole.Operator);
        var (http, _, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var pc1 = await db.Stations.SingleAsync(s => s.Number == 1, Ct);
            pc1.DisplayName = "  +PC1-SIM";

            var opened = new DateTimeOffset(2026, 4, 10, 8, 0, 0, TimeSpan.Zero); // 10:00:00 CEST (UTC+2)
            var closed = opened.AddMinutes(72); // 11:12:00 CEST, 3,60 €
            var sessionId = DailyReportTests.SeedClosedSession(db, pc1.Id, opened, closed, 300, PaymentStatus.Paid, 360);

            db.SessionEvents.Add(new EntitySessionEvent
            {
                Id = Guid.CreateVersion7(closed.AddSeconds(1)),
                SessionId = sessionId,
                StationId = pc1.Id,
                Type = SessionEventType.Adjusted,
                OccurredAt = closed.AddSeconds(1),
                Source = SessionEventSource.Server,
                ActorId = op.Id,
                PayloadJson = JsonDefaults.Serialize(new AdjustedData("@SUM(A1:A2)", null, closed, null)),
                RecordedAt = closed.AddSeconds(1),
            });

            await db.SaveChangesAsync(Ct);
        });

        // 1. Default senza from/to -> 200 OK, range 2026-03-12..2026-04-10, BOM, CRLF stretto, 17 colonne, formula neutralizzata.
        using (var defaultRes = await http.GetAsync("/api/sessions/export.csv", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, defaultRes.StatusCode);
            Assert.True(defaultRes.Headers.CacheControl?.NoStore);
            Assert.Equal("attachment", defaultRes.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal(
                "underdome-sessioni-2026-03-12-2026-04-10.csv",
                defaultRes.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

            var bytes = await defaultRes.Content.ReadAsByteArrayAsync(Ct);
            Assert.True(bytes.Length >= 3);
            Assert.Equal(0xEF, bytes[0]);
            Assert.Equal(0xBB, bytes[1]);
            Assert.Equal(0xBF, bytes[2]);

            var csv = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            // Nessun '\n' non preceduto da '\r'.
            Assert.DoesNotContain("\n", csv.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            Assert.Equal(17, lines[0].Split(';').Length);
            Assert.Equal(17, lines[1].Split(';').Length);

            Assert.Contains(";'  +PC1-SIM;", lines[1], StringComparison.Ordinal);
            Assert.Contains(";2026-04-10 10:00:00;", lines[1], StringComparison.Ordinal);
            Assert.Contains(";3,60;360;", lines[1], StringComparison.Ordinal);
            Assert.EndsWith(";Si;'@SUM(A1:A2)", lines[1], StringComparison.Ordinal);
        }

        // 2. Intervallo esattamente 366 giorni -> 200 OK; 367 giorni -> 400 BadRequest; from > to -> 400.
        using (var ok366 = await http.GetAsync("/api/sessions/export.csv?from=2025-04-10&to=2026-04-10", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ok366.StatusCode);
        }

        using (var bad367 = await http.GetAsync("/api/sessions/export.csv?from=2025-04-09&to=2026-04-10", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad367.StatusCode);
        }

        using (var badOrder = await http.GetAsync("/api/sessions/export.csv?from=2026-04-11&to=2026-04-10", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badOrder.StatusCode);
        }
    }
}
