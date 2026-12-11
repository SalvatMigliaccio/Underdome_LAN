using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: D-20, D-19, CV-02 - Shutdown su sessione aperta -> 409; end-and-shutdown -> CleanupSucceeded emette Shutdown; CleanupFailed annulla Shutdown (criterio 5).
public sealed class EndAndShutdownTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "D-20")]
    [Trait("Req", "D-19")]
    [Trait("Req", "CV-02")]
    public async Task EndAndShutdown_EmitsShutdownAfterCleanupSucceeded()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:HubClientTimeoutSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "D20Op", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));

        // Apri sessione e avvia gioco (InGame).
        Guid sessionId;
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var opened = await sessions.OpenSessionAsync(enrolled.StationId, Actor.Operator(op.Id), Ct);
            Assert.True(opened.IsOk);
            sessionId = opened.SessionId!.Value;
        }

        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 4, AgentEventType.FirstGameStarted, clock.GetUtcNow(), new GamePayload(sessionId, null, "valorant.exe")));

        // 1. Shutdown diretto in InGame -> 409 con code "session_open_confirm_required".
        using (var shutdownRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{enrolled.StationId:D}/commands", csrf, new { type = "Shutdown" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, shutdownRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await shutdownRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            Assert.Equal("session_open_confirm_required", doc.RootElement.GetProperty("code").GetString());
        }

        // 2. Chiama POST /api/stations/{id}/end-and-shutdown con paid=true -> 200 con bill e cleanupCommandId.
        clock.Advance(TimeSpan.FromMinutes(10));
        using (var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{enrolled.StationId:D}/end-and-shutdown", csrf, new { paid = true }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
            using var doc = await JsonDocument.ParseAsync(await endRes.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
            Assert.True(doc.RootElement.TryGetProperty("bill", out var billProp));
            Assert.Equal(sessionId, billProp.GetProperty("sessionId").GetGuid());
            Assert.True(doc.RootElement.TryGetProperty("cleanupCommandId", out var cmdProp));
            Assert.NotEqual(Guid.Empty, cmdProp.GetGuid());
        }

        // Verifica PendingShutdownAfterCleanup == true e stato == Cleaning.
        var stationBeforeCleanup = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled.StationId, Ct));
        Assert.Equal(StationState.Cleaning, stationBeforeCleanup.CurrentState);
        Assert.True(stationBeforeCleanup.PendingShutdownAfterCleanup);

        // 3. Agente invia CleanupSucceeded -> flag azzerato ed emesso automaticamente CommandType.Shutdown.
        var cleanupAck = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 5, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));
        Assert.Equal(5, cleanupAck.LastSequence);

        var stationAfterCleanup = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled.StationId, Ct));
        Assert.Equal(StationState.Ready, stationAfterCleanup.CurrentState);
        Assert.False(stationAfterCleanup.PendingShutdownAfterCleanup);

        var shutdownCmd = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Commands.AsNoTracking()
                .SingleOrDefaultAsync(c => c.StationId == enrolled.StationId && c.Type == CommandType.Shutdown, Ct));
        Assert.NotNull(shutdownCmd);

        // Agente riceve il comando Shutdown.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !agent.Commands.Any(c => c.CommandId == shutdownCmd.Id))
        {
            await Task.Delay(25, Ct);
        }

        Assert.Contains(agent.Commands, c => c.CommandId == shutdownCmd.Id && c.Type == CommandType.Shutdown);
    }

    [Fact]
    [Trait("Req", "D-20")]
    [Trait("Req", "CV-02")]
    public async Task EndAndShutdown_WhenCleanupFails_ClearsFlagAndDoesNotEmitShutdown()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["Agents:HubClientTimeoutSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "D20FailOp", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        var enrolled = await FakeAgent.EnrollAsync(factory, 2);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));

        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var opened = await sessions.OpenSessionAsync(enrolled.StationId, Actor.Operator(op.Id), Ct);
            Assert.True(opened.IsOk);
        }

        using (var endRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf($"/api/stations/{enrolled.StationId:D}/end-and-shutdown", csrf, new { paid = false }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, endRes.StatusCode);
        }

        // Agente invia CleanupFailed -> stato Blocked, PendingShutdownAfterCleanup = false, nessun Shutdown.
        var failAck = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 4, AgentEventType.CleanupFailed, clock.GetUtcNow(), new CleanupFailedPayload("profile_locked")));
        Assert.Equal(4, failAck.LastSequence);

        var station = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled.StationId, Ct));
        Assert.Equal(StationState.Blocked, station.CurrentState);
        Assert.False(station.PendingShutdownAfterCleanup);

        var hasShutdown = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Commands.AsNoTracking()
                .AnyAsync(c => c.StationId == enrolled.StationId && c.Type == CommandType.Shutdown, Ct));
        Assert.False(hasShutdown);
    }
}
