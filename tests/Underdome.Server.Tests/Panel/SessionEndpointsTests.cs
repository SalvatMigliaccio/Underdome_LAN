using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-06, TR-02, TR-05, D-19, D-08, PN-03 - Ciclo completo sessione via REST e casi obbligatori billing-rules (piano 018, criterio 1).
public sealed class SessionEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, string?> LongAgentTimeouts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Agents:HubClientTimeoutSeconds"] = "3600",
        ["Agents:OfflineAfterSeconds"] = "3600",
        ["Agents:PresenceCheckSeconds"] = "3600",
    };

    [Fact]
    [Trait("Req", "PN-06")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-05")]
    [Trait("Req", "D-19")]
    [Trait("Req", "PN-03")]
    public async Task FullSessionLifecycle_ViaRest_OpenPauseResumeEndSettleUnpaidPay()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "MaxCassa", "123456", OperatorRole.Operator);
        await SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, cookieHeader) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await using var panelHub = await FakePanelClient.ConnectAsync(factory, cookieHeader);

        var (stationId, agent) = await PrepareReadyStationAsync(factory, 1, clock);
        await using var agentGuard = agent;

        // 1. POST /api/stations/{id}/sessions -> 201 Created.
        Guid sessionId;
        using (var openRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{stationId:D}/sessions", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Created, openRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await openRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            sessionId = doc.RootElement.GetProperty("sessionId").GetGuid();
            var commandId = doc.RootElement.GetProperty("commandId").GetGuid();
            Assert.NotEqual(Guid.Empty, sessionId);
            Assert.NotEqual(Guid.Empty, commandId);
            Assert.Equal($"/api/sessions/{sessionId:D}", openRes.Headers.Location?.ToString());
        }

        // 10 minuti di attesa prima del primo gioco (non fatturati, TR-03).
        clock.Advance(TimeSpan.FromMinutes(10));
        await agent.ReportEventsAsync(new AgentEvent(
            Guid.CreateVersion7(clock.GetUtcNow()),
            4,
            AgentEventType.FirstGameStarted,
            clock.GetUtcNow(),
            new GamePayload(sessionId, CatalogSeed.DefaultGameId, "valorant.exe")));

        // 30 minuti di gioco, poi 15 minuti di pausa via REST, poi 15 minuti di gioco -> 45 min effettivi = 2,25 € (225 c).
        clock.Advance(TimeSpan.FromMinutes(30));
        using (var pauseRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/pause", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, pauseRes.StatusCode);
        }

        clock.Advance(TimeSpan.FromMinutes(15));
        using (var resumeRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/resume", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, resumeRes.StatusCode);
        }

        clock.Advance(TimeSpan.FromMinutes(15));

        // 2. POST /api/sessions/{id}/end -> 200 OK con BillView (225 c, 900 s pausa).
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
            Assert.Equal(sessionId, bill.SessionId);
            Assert.Equal(2700, bill.EffectiveSeconds);
            Assert.Equal(2700, bill.BilledSeconds);
            Assert.Equal(900, bill.PausedSeconds);
            Assert.False(bill.MinimumApplied);
            Assert.Equal(225, bill.AmountCents);
            Assert.Equal(PaymentStatus.Unpaid, bill.PaymentStatus);
        }

        // Verifica notifica hub SessionClosed.
        await TimerTimeProvider.WaitUntilAsync(
            () => panelHub.SessionsClosed.Any(b => b.SessionId == sessionId),
            "notifica hub SessionClosed");

        // 3. POST /api/sessions/{id}/settle { paid: false } -> BeginCleanup emesso, PaymentStatus resta Unpaid.
        using (var settleRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/settle", csrf, new { paid = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, settleRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await settleRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(PaymentStatus.Unpaid, bill.PaymentStatus);
            Assert.Equal(225, bill.AmountCents);
        }

        var cleanupCmd = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Commands.AsNoTracking()
                .SingleOrDefaultAsync(c => c.StationId == stationId && c.Type == CommandType.BeginCleanup, Ct));
        Assert.NotNull(cleanupCmd);

        // 4. POST /api/sessions/{id}/pay -> PaymentStatus = Paid.
        using (var payRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/pay", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, payRes.StatusCode);
            var bill = await JsonSerializer.DeserializeAsync<BillView>(
                await payRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(bill);
            Assert.Equal(PaymentStatus.Paid, bill.PaymentStatus);
            Assert.Equal(225, bill.AmountCents);
        }

        // Seconda chiamata a /pay -> 409 Conflict.
        using (var payAgainRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/pay", csrf),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, payAgainRes.StatusCode);
        }

        // 5. GET /api/sessions/{id} -> SessionDetailView completo.
        using (var detailRes = await http.GetAsync($"/api/sessions/{sessionId:D}", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
            var detail = await JsonSerializer.DeserializeAsync<SessionDetailView>(
                await detailRes.Content.ReadAsStreamAsync(Ct),
                JsonDefaults.Options,
                Ct);
            Assert.NotNull(detail);
            Assert.Equal(sessionId, detail.Bill.SessionId);
            Assert.Equal(op.Name, detail.OpenedByName);
            Assert.Equal(op.Name, detail.PaidByName);
            Assert.NotNull(detail.PaidAt);
            Assert.Equal(SessionStatus.Closed, detail.Status);
            Assert.NotEmpty(detail.Events);
        }
    }

    [Theory]
    [Trait("Req", "PN-06")]
    [Trait("Req", "TR-02")]
    [Trait("Req", "TR-03")]
    [InlineData(1, 20, true, 150, true)]    // PC 1 (3,00 €/h), 20 min -> minimo 1,50 €
    [InlineData(11, 20, true, 200, true)]   // PC 11 simulatore (4,00 €/h), 20 min -> minimo 2,00 €
    [InlineData(1, 100, true, 500, false)]  // PC 1 (3,00 €/h), 1h 40m -> 5,00 €
    [InlineData(11, 100, true, 667, false)] // PC 11 simulatore (4,00 €/h), 1h 40m -> 6,67 €
    [InlineData(1, 0, false, 150, true)]    // PC 1 (3,00 €/h), nessun gioco avviato -> minimo 1,50 €
    public async Task BillingRules_EndToEndViaRest_MatchesExpectedAmounts(
        int stationNumber,
        int playMinutes,
        bool startGame,
        long expectedCents,
        bool expectedMinimumApplied)
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "BillOp", "123456", OperatorRole.Operator);
        await SetPanelInactivityMinutesAsync(factory, 480);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var (stationId, agent) = await PrepareReadyStationAsync(factory, stationNumber, clock);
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

        if (startGame)
        {
            await agent.ReportEventsAsync(new AgentEvent(
                Guid.CreateVersion7(clock.GetUtcNow()),
                4,
                AgentEventType.FirstGameStarted,
                clock.GetUtcNow(),
                new GamePayload(sessionId, CatalogSeed.DefaultGameId, "game.exe")));
            clock.Advance(TimeSpan.FromMinutes(playMinutes));
        }
        else
        {
            clock.Advance(TimeSpan.FromMinutes(12));
        }

        using var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{sessionId:D}/end", csrf),
            Ct);
        Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);

        var bill = await JsonSerializer.DeserializeAsync<BillView>(
            await endRes.Content.ReadAsStreamAsync(Ct),
            JsonDefaults.Options,
            Ct);
        Assert.NotNull(bill);
        Assert.Equal(expectedCents, bill.AmountCents);
        Assert.Equal(expectedMinimumApplied, bill.MinimumApplied);
        if (!startGame)
        {
            Assert.Null(bill.TimeStartedAt);
        }
    }

    [Fact]
    [Trait("Req", "PN-06")]
    public async Task SessionEndpoints_ErrorStatuses_NotFoundAndBadRequest()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock, extraSettings: LongAgentTimeouts);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "ErrOp", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var missingId = Guid.NewGuid();
        using var getMissing = await http.GetAsync($"/api/sessions/{missingId:D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, getMissing.StatusCode);

        using var openMissing = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{missingId:D}/sessions", csrf),
            Ct);
        Assert.Equal(HttpStatusCode.NotFound, openMissing.StatusCode);

        using var settleBadBody = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/sessions/{missingId:D}/settle", csrf, new { }),
            Ct);
        Assert.Equal(HttpStatusCode.BadRequest, settleBadBody.StatusCode);
    }

    internal static async Task SetPanelInactivityMinutesAsync(UnderdomeServerFactory factory, int minutes)
    {
        await PanelAuthTestHost.WithDbAsync(factory, async db =>
        {
            var setting = await db.Settings.SingleAsync(s => s.Key == SettingKeys.PanelInactivityMinutes, Ct);
            setting.Value = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await db.SaveChangesAsync(Ct);
        });
    }

    internal static async Task<(Guid StationId, FakeAgent Agent)> PrepareReadyStationAsync(
        UnderdomeServerFactory factory,
        int stationNumber,
        TimerTimeProvider clock)
    {
        var enrolled = await FakeAgent.EnrollAsync(factory, stationNumber);
        await CatalogSeed.AddGameAsync(factory, enrolled.StationId); // piano 035: voce Game assegnata (TR-03)
        var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));
        return (enrolled.StationId, agent);
    }
}
