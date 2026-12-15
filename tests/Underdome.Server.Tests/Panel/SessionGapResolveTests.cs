using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: TR-06, PN-05, NF-06 - Risoluzione buchi di sessione (billable=false/true) e chiusura automatica alert SessionGap (piano 018, criterio 3).
public sealed class SessionGapResolveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, string?> LongAgentTimeouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agents:HubClientTimeoutSeconds"] = "3600",
        ["Agents:OfflineAfterSeconds"] = "3600",
        ["Agents:PresenceCheckSeconds"] = "3600",
    };

    [Fact]
    [Trait("Req", "TR-06")]
    [Trait("Req", "PN-05")]
    [Trait("Req", "NF-06")]
    public async Task ResolveGap_NonBillableVsBillable_UpdatesBillAndAcknowledgesAlert()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "GapOp", "123456", OperatorRole.Operator);
        await SessionEndpointsTests.SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await using var panelHub = await FakePanelClient.ConnectAsync(factory, cookieHeader);

        var (stationId, agent) = await SessionEndpointsTests.PrepareReadyStationAsync(factory, 1, clock);
        await using var agentGuard = agent;

        // Apri sessione, avvia gioco, 60 min con GapDetected di 20 min nel mezzo.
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
        var ackGame = await agent.ReportEventsAsync(new AgentEvent(
            Guid.CreateVersion7(gameStart),
            4,
            AgentEventType.FirstGameStarted,
            gameStart,
            new GamePayload(sessionId, CatalogSeed.DefaultGameId, "valorant.exe")));
        Assert.Equal(4, ackGame.LastSequence);

        var gapFrom = gameStart.AddMinutes(15);
        var gapTo = gameStart.AddMinutes(35);
        clock.Advance(TimeSpan.FromMinutes(35));

        var gapEventId = Guid.CreateVersion7(clock.GetUtcNow());
        var ackGap = await agent.ReportEventsAsync(new AgentEvent(
            gapEventId,
            5,
            AgentEventType.GapDetected,
            clock.GetUtcNow(),
            new GapPayload(sessionId, gapFrom, gapTo)));
        Assert.Equal(5, ackGap.LastSequence);

        // Verifica alert SessionGap aperto.
        var openAlertBefore = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking()
                .SingleOrDefaultAsync(a => a.SessionId == sessionId && a.Type == AlertType.SessionGap && a.AcknowledgedAt == null, Ct));
        Assert.NotNull(openAlertBefore);

        // Avanza fino a 60 min totali e chiudi sessione: di default il buco si fattura (300 c, UnresolvedGaps = 1).
        clock.Advance(TimeSpan.FromMinutes(25));
        using (var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/end", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await endRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(300, bill.AmountCents);
            Assert.Equal(1, bill.UnresolvedGaps);
        }

        // 1. Risolvi buco come NON fatturabile (billable=false) -> 40 min -> 200 c, UnresolvedGaps=0, alert chiuso!
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var resolveFalse = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/gaps/{gapEventId:D}/resolve", csrf, new { billable = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, resolveFalse.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await resolveFalse.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(200, bill.AmountCents);
            Assert.Equal(2400, bill.EffectiveSeconds);
            Assert.Equal(0, bill.UnresolvedGaps);
        }

        var alertAfter = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Alerts.AsNoTracking().SingleAsync(a => a.Id == openAlertBefore.Id, Ct));
        Assert.Equal(op.Id, alertAfter.AcknowledgedBy);
        Assert.NotNull(alertAfter.AcknowledgedAt);

        await TimerTimeProvider.WaitUntilAsync(
            () => panelHub.AlertsAcknowledged.Any(a => a.AlertId == openAlertBefore.Id),
            "notifica hub AlertAcknowledged");

        // 2. Risolvi lo stesso buco come fatturabile (billable=true, append-only ultima decisione) -> 60 min -> 300 c, UnresolvedGaps=0.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var resolveTrue = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/gaps/{gapEventId:D}/resolve", csrf, new { billable = true }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, resolveTrue.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await resolveTrue.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(300, bill.AmountCents);
            Assert.Equal(3600, bill.EffectiveSeconds);
            Assert.Equal(0, bill.UnresolvedGaps);
        }

        // Verifica AuditEntry SessionGapResolved.
        var audits = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.AuditEntries.AsNoTracking()
                .Where(a => a.Action == AuditActions.SessionGapResolved && a.TargetId == sessionId.ToString())
                .ToListAsync(Ct));
        Assert.Equal(2, audits.Count);

        // Verifica 404 su gapEventId sconosciuto.
        using var notFoundRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/gaps/{Guid.NewGuid():D}/resolve", csrf, new { billable = false }),
            Ct);
        Assert.Equal(HttpStatusCode.NotFound, notFoundRes.StatusCode);
    }
}
