using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Domain.Sessions;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-09, NF-06 - Rettifiche manuali append-only con motivo obbligatorio e audit operatore (piano 018, criterio 2).
public sealed class SessionAdjustTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, string?> LongAgentTimeouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agents:HubClientTimeoutSeconds"] = "3600",
        ["Agents:OfflineAfterSeconds"] = "3600",
        ["Agents:PresenceCheckSeconds"] = "3600",
    };

    [Fact]
    [Trait("Req", "PN-09")]
    [Trait("Req", "NF-06")]
    public async Task AdjustSession_RejectsInvalidRequests_AndAppendsAdjustmentWithAudit()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "MaxAdjust", "123456", OperatorRole.Operator);
        await SessionEndpointsTests.SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var (stationId, agent) = await SessionEndpointsTests.PrepareReadyStationAsync(factory, 1, clock);
        await using var agentGuard = agent;

        // Apri sessione, 60 min di gioco -> 300 c, poi chiudi.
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
            new GamePayload(sessionId, CatalogSeed.DefaultGameId, "cs2.exe")));
        clock.Advance(TimeSpan.FromMinutes(60));

        using (var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/end", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        }

        var eventsBefore = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.SessionEvents.AsNoTracking()
                .Where(e => e.SessionId == sessionId)
                .OrderBy(e => e.Id)
                .ToListAsync(Ct));

        // 1. Motivo vuoto -> 400.
        using (var badReason = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, new { reason = "", amountOverrideCents = 200 }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badReason.StatusCode);
        }

        // 2. Motivo con caratteri di controllo -> 400.
        using (var badControl = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, new { reason = "Sconto\nguasto", amountOverrideCents = 200 }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badControl.StatusCode);
        }

        // 3. Nessun campo valorizzato -> 400.
        using (var noFields = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, new { reason = "Sconto guasto" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noFields.StatusCode);
        }

        // 4. Importo negativo -> 400.
        using (var negativeAmount = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, new { reason = "Sconto guasto", amountOverrideCents = -50 }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, negativeAmount.StatusCode);
        }

        // 5. Rettifica valida con amountOverrideCents = 200 -> 200 OK.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var okRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, new { reason = "Sconto guasto", amountOverrideCents = 200 }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await okRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(200, bill.AmountCents);
            Assert.True(bill.IsOverridden);
        }

        // Verifica DB: eventi precedenti intatti + 1 nuovo evento Adjusted + cache Session.AmountCents aggiornata.
        var eventsAfter = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.SessionEvents.AsNoTracking()
                .Where(e => e.SessionId == sessionId)
                .OrderBy(e => e.Id)
                .ToListAsync(Ct));
        Assert.Equal(eventsBefore.Count + 1, eventsAfter.Count);
        foreach (var prev in eventsBefore)
        {
            var current = Assert.Single(eventsAfter, e => e.Id == prev.Id);
            Assert.Equal(prev.Type, current.Type);
            Assert.Equal(prev.OccurredAt, current.OccurredAt);
            Assert.Equal(prev.PayloadJson, current.PayloadJson);
        }

        var adjustedEvent = Assert.Single(eventsAfter, e => e.Type == SessionEventType.Adjusted);
        Assert.Equal(op.Id, adjustedEvent.ActorId);

        var sessionRow = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Sessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct));
        Assert.Equal(200, sessionRow.AmountCents);

        // Verifica AuditEntry SessionAdjusted con operatore.
        var audit = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.AuditEntries.AsNoTracking()
                .SingleOrDefaultAsync(a => a.Action == AuditActions.SessionAdjusted && a.TargetId == sessionId.ToString(), Ct));
        Assert.NotNull(audit);
        Assert.Equal(op.Id, audit.ActorId);
        Assert.Contains("Sconto guasto", audit.DetailsJson, StringComparison.Ordinal);

        // Verifica clearAmountOverride -> ripristina calcolo 300 c.
        clock.Advance(TimeSpan.FromMinutes(1));
        using (var clearRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/adjust", csrf, new { reason = "Ripristino importo calcolato", clearAmountOverride = true }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, clearRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await clearRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(300, bill.AmountCents);
            Assert.False(bill.IsOverridden);
        }

        // Verifica GET /api/sessions/{id} espone le rettifiche con ActorName.
        using (var detailRes = await http.GetAsync($"/api/sessions/{sessionId:D}", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
            var detail = await JsonSerializer.DeserializeAsync<SessionDetailView>(
                await detailRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(detail);
            Assert.Equal(2, detail.Adjustments.Count);
            Assert.Equal("Sconto guasto", detail.Adjustments[0].Reason);
            Assert.Equal(op.Name, detail.Adjustments[0].ActorName);
            Assert.Equal(200, detail.Adjustments[0].AmountOverrideCents);
        }
    }
}
