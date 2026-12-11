using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Panel.Endpoints;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-03, PN-04, D-22, D-28, NF-06 - comandi singoli e di gruppo con regole di stato e audit con OperatorId (criterio 4).
public sealed class PanelCommandsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "PN-03")]
    [Trait("Req", "D-22")]
    [Trait("Req", "D-28")]
    [Trait("Req", "NF-06")]
    public async Task SingleCommands_RespectStateRules_RecordOperatorAudit_AndNotifyHub()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "CmdOp", "123456", OperatorRole.Operator);
        var (http, csrf, cookie) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;
        await using var panel = await FakePanelClient.ConnectAsync(factory, cookie);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();
        await agent.ReportEventsAsync(
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 1, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.AgentStarted)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 2, AgentEventType.StateChanged, clock.GetUtcNow(), new StateChangedPayload(AgentStateTrigger.BootCompletedNoSession)),
            new AgentEvent(Guid.CreateVersion7(clock.GetUtcNow()), 3, AgentEventType.CleanupSucceeded, clock.GetUtcNow(), null));

        // ShowMessage valido su postazione Ready -> 202 Accepted.
        using (var msgRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf(
                $"/api/stations/{enrolled.StationId:D}/commands",
                csrf,
                new { type = "ShowMessage", payload = new { text = "Chiusura tra 10 minuti" } }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, msgRes.StatusCode);
        }

        // Lock valido in Ready (D-28) -> 202 Accepted.
        using (var lockRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf(
                $"/api/stations/{enrolled.StationId:D}/commands",
                csrf,
                new { type = "Lock" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, lockRes.StatusCode);
        }

        // RetryCleanup non ammesso in Ready (solo in Blocked, D-22) -> 409 Conflict.
        using (var retryRes = await http.SendAsync(
            FakePanelClient.PostWithCsrf(
                $"/api/stations/{enrolled.StationId:D}/commands",
                csrf,
                new { type = "RetryCleanup" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, retryRes.StatusCode);
        }

        // Comando di sessione non ammesso sull'endpoint comandi -> 400 BadRequest.
        using (var forbiddenCmd = await http.SendAsync(
            FakePanelClient.PostWithCsrf(
                $"/api/stations/{enrolled.StationId:D}/commands",
                csrf,
                new { type = "GrantAccess" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, forbiddenCmd.StatusCode);
        }

        // Evento CommandStatusChanged notificato su /hubs/panel.
        var statusEvent = await FakePanelClient.WaitForAsync(
            panel.CommandStatuses,
            c => c.StationId == enrolled.StationId && c.Type == CommandType.ShowMessage);
        Assert.Equal(CommandStatus.Delivered, statusEvent.Status);

        // Audit registrato con Actor.Operator(op.Id).
        var audits = await PanelAuthTestHost.GetAllAuditAsync(factory);
        Assert.Contains(audits, a =>
            a.Action == AuditActions.CommandIssued
            && a.ActorType == ActorType.Operator
            && a.ActorId == op.Id);
    }

    [Fact]
    [Trait("Req", "PN-04")]
    [Trait("Req", "NF-06")]
    public async Task GroupCommands_ShutdownIdleAndMaintenanceIdle_TargetOnlyOnlineReadyStations()
    {
        var clock = new TimerTimeProvider(TestData.T0);
        await using var factory = PanelAuthTestHost.Create(clock);

        var op = await PanelAuthTestHost.SeedOperatorAsync(factory, "GroupOp", "123456", OperatorRole.Operator);
        var (http, csrf, _) = await FakePanelClient.LoginAsync(factory, op.Id, "123456");
        using var _ = http;

        Guid pc1Id; // InGame online
        Guid pc2Id; // Ready online
        Guid pc3Id; // Off offline

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            var presence = scope.ServiceProvider.GetRequiredService<StationPresenceTracker>();
            var stateService = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();

            pc1Id = (await db.Stations.SingleAsync(s => s.Number == 1, Ct)).Id;
            pc2Id = (await db.Stations.SingleAsync(s => s.Number == 2, Ct)).Id;
            pc3Id = (await db.Stations.SingleAsync(s => s.Number == 3, Ct)).Id;

            // PC 1: InGame online.
            presence.MarkOnline(pc1Id, clock.GetUtcNow());
            await stateService.ApplyAsync(pc1Id, StationTrigger.AgentStarted, Actor.Agent(pc1Id), cancellationToken: Ct);
            await stateService.ApplyAsync(pc1Id, StationTrigger.BootCompletedNoSession, Actor.Agent(pc1Id), cancellationToken: Ct);
            await stateService.ApplyAsync(pc1Id, StationTrigger.CleanupSucceeded, Actor.Agent(pc1Id), cancellationToken: Ct);
            var open = await sessions.OpenSessionAsync(pc1Id, Actor.Operator(op.Id), Ct);
            await sessions.RecordGameStartedAsync(
                open.SessionId!.Value,
                Guid.CreateVersion7(clock.GetUtcNow()),
                clock.GetUtcNow(),
                1,
                new GamePayload(open.SessionId.Value, null, "game.exe"),
                Ct);

            // PC 2: Ready online.
            presence.MarkOnline(pc2Id, clock.GetUtcNow());
            await stateService.ApplyAsync(pc2Id, StationTrigger.AgentStarted, Actor.Agent(pc2Id), cancellationToken: Ct);
            await stateService.ApplyAsync(pc2Id, StationTrigger.BootCompletedNoSession, Actor.Agent(pc2Id), cancellationToken: Ct);
            await stateService.ApplyAsync(pc2Id, StationTrigger.CleanupSucceeded, Actor.Agent(pc2Id), cancellationToken: Ct);

            // PC 3: resta Off offline (stato iniziale).
        }

        // ShutdownIdle -> solo PC 2 riceve Shutdown.
        using (var res = await http.SendAsync(
            FakePanelClient.PostWithCsrf("/api/stations/commands", csrf, new { action = "ShutdownIdle" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<StationEndpoints.GroupCommandResponse>(Ct);
            Assert.NotNull(body);
            Assert.Equal("ShutdownIdle", body.Action);
            var only = Assert.Single(body.Results);
            Assert.Equal(pc2Id, only.StationId);
            Assert.Equal(2, only.StationNumber);
            Assert.Equal("Issued", only.Outcome);
            Assert.NotNull(only.CommandId);
        }

        // MaintenanceIdle -> solo PC 2 riceve EnterMaintenance.
        using (var res = await http.SendAsync(
            FakePanelClient.PostWithCsrf("/api/stations/commands", csrf, new { action = "MaintenanceIdle" }),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<StationEndpoints.GroupCommandResponse>(Ct);
            Assert.NotNull(body);
            Assert.Equal("MaintenanceIdle", body.Action);
            var only = Assert.Single(body.Results);
            Assert.Equal(pc2Id, only.StationId);
            Assert.Equal("Issued", only.Outcome);
        }

        // Verifica in DB: nessun Shutdown o EnterMaintenance emesso per PC 1 (InGame) o PC 3 (Off).
        var issuedCommands = await PanelAuthTestHost.WithDbAsync(
            factory,
            db => db.Commands.AsNoTracking()
                .Where(c => c.Type == CommandType.Shutdown || c.Type == CommandType.EnterMaintenance)
                .ToListAsync(Ct));
        Assert.Equal(2, issuedCommands.Count);
        Assert.All(issuedCommands, c =>
        {
            Assert.Equal(pc2Id, c.StationId);
            Assert.Equal(op.Id, c.IssuedBy);
        });
        Assert.DoesNotContain(issuedCommands, c => c.StationId == pc1Id || c.StationId == pc3Id);
    }
}
