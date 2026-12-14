using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Panel.Hubs;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-02, NF-02, SC-14 - eventi real-time su /hubs/panel per richieste di accesso e rivalidazione connessioni (criterio 3).
public sealed class PanelHubRealtimeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-02")]
    [Trait("Req", "NF-02")]
    public async Task AccessRequestLifecycle_PushesRealtimeNotificationsToPanelHub()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["AccessRequests:SweepIntervalSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "MaxOp", "123456", OperatorRole.Operator);
        var (http, csrf, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);

        // Registra e connette agente su PC 1 (portandolo in Ready).
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var bootAck = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));
        Assert.Equal(3, bootAck.LastSequence);

        // 1. Agente invia AccessRequested -> pannello riceve AccessRequestCreated e StationChanged.
        var reqAck = await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 4, AgentEventType.AccessRequested, clock.GetUtcNow(), null));
        Assert.Equal(4, reqAck.LastSequence);

        var created = await FakePanelClient.WaitForAsync(panel.AccessRequestsCreated, r => r.StationId == enrolled.StationId);
        Assert.Equal(1, created.StationNumber);
        Assert.Equal(AccessRequestStatus.Pending, created.Status);

        var stAfterReq = await FakePanelClient.WaitForAsync(
            panel.StationChanges,
            s => s.Id == enrolled.StationId && s.State == StationState.AccessRequested);
        Assert.NotNull(stAfterReq.PendingAccessRequest);
        Assert.Equal(created.Id, stAfterReq.PendingAccessRequest.Id);

        // GET /api/access-requests?status=Pending la mostra.
        var pendingList = await http.GetFromJsonAsync<List<AccessRequestView>>("/api/access-requests?status=Pending", Ct);
        Assert.NotNull(pendingList);
        Assert.Contains(pendingList, r => r.Id == created.Id);

        // 2. Operatore accetta -> pannello riceve AccessRequestResolved (Accepted) e StationChanged (SessionOpen).
        using (var acceptRes = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/access-requests/{created.Id:D}/accept", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, acceptRes.StatusCode);
        }

        var resolved = await FakePanelClient.WaitForAsync(
            panel.AccessRequestsResolved,
            r => r.Id == created.Id && r.Status == AccessRequestStatus.Accepted);
        Assert.Equal(op.Id, resolved.HandledBy);
        Assert.NotNull(resolved.SessionId);

        var stAfterAccept = await FakePanelClient.WaitForAsync(
            panel.StationChanges,
            s => s.Id == enrolled.StationId && s.State == StationState.SessionOpen);
        Assert.NotNull(stAfterAccept.ActiveSession);
        Assert.Equal(resolved.SessionId, stAfterAccept.ActiveSession.SessionId);
    }

    [Fact]
    [Trait("Req", "PN-02")]
    [Trait("Req", "NF-02")]
    public async Task AccessRequestRejectAndExpire_PushAccessRequestResolvedAndStationChanged()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["AccessRequests:SweepIntervalSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "MaxOp2", "123456", OperatorRole.Operator);
        var (http, csrf, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);

        var enrolled = await FakeAgent.EnrollAsync(factory, 2);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 4, AgentEventType.AccessRequested, clock.GetUtcNow(), null));

        var req1 = await FakePanelClient.WaitForAsync(panel.AccessRequestsCreated, r => r.StationId == enrolled.StationId);
        using (var rejectRes = await http.SendAsync(FakePanelClient.PostWithCsrf($"/api/access-requests/{req1.Id:D}/reject", csrf), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        }

        var rejected = await FakePanelClient.WaitForAsync(
            panel.AccessRequestsResolved,
            r => r.Id == req1.Id && r.Status == AccessRequestStatus.Rejected);
        Assert.Equal(op.Id, rejected.HandledBy);

        // Seconda richiesta fatta scadere.
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 5, AgentEventType.AccessRequested, clock.GetUtcNow(), null));
        var req2 = await FakePanelClient.WaitForAsync(panel.AccessRequestsCreated, r => r.Id != req1.Id);

        clock.Advance(TimeSpan.FromMinutes(10));
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var expiredCount = await sessions.ExpireAccessRequestsAsync(Ct);
            Assert.Equal(1, expiredCount);
        }

        var expired = await FakePanelClient.WaitForAsync(
            panel.AccessRequestsResolved,
            r => r.Id == req2.Id && r.Status == AccessRequestStatus.Expired);
        Assert.Null(expired.HandledBy);
    }

    [Fact]
    [Trait("Req", "SC-14")]
    public async Task PanelConnectionRevalidator_ClosesHubConnectionWhenOperatorDisabledOrLoggedOut()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(
            clock,
            extraSettings: new Dictionary<string, string?>
            {
                ["AccessRequests:SweepIntervalSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "3600",
                ["Agents:PresenceCheckSeconds"] = "3600",
            });

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "RevalOp", "123456", OperatorRole.Operator);
        var (http, _, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);
        await PanelAuthTestHost.WaitForPanelConnectionsAsync(factory, c => c.Count == 1 && c[0].OperatorId == op.Id);

        // Disabilita l'operatore in DB e chiama il revalidator.
        using (var scope = factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<OperatorService>();
            var updated = await service.UpdateAsync(
                op.Id,
                new UpdateOperatorCommand(Name: null, Role: null, IsEnabled: false, NewPin: null, Unlock: null),
                Actor.System,
                Ct);
            Assert.Equal(OperatorMutationStatus.Ok, updated.Status);

            var revalidator = scope.ServiceProvider.GetRequiredService<PanelConnectionRevalidator>();
            var closed = await revalidator.RevalidateAsync(Ct);
            Assert.Equal(1, closed);
        }

        var closedTask = await Task.WhenAny(panel.Closed, Task.Delay(TimeSpan.FromSeconds(5), Ct));
        Assert.Same(panel.Closed, closedTask);
    }
}
