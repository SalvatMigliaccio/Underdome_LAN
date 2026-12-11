using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Sessions;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: NF-02, AG-03, SC-13, WL-05, D-22, D-28, NF-06 - consegna immediata, postazione offline/Hello/scadenza,
// esito idempotente e comando altrui, effetti di Shutdown/RetryCleanup/EnterMaintenance/Lock, registro (piano 011, criteri 3-5, 7, 9).
public sealed class CommandDeliveryTests
{
    [Fact]
    [Trait("Req", "NF-02")]
    [Trait("Req", "AG-03")]
    [Trait("Req", "NF-06")]
    public async Task Issue_OnlineStation_DeliversCommandWithinTwoSecondsAndMarksDelivered()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await TransitionStationAsync(factory, enrolled.StationId, StationState.Ready, ct);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var sw = Stopwatch.StartNew();
        IssueResult issued;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            issued = await commands.IssueAsync(
                enrolled.StationId,
                CommandType.ShowMessage,
                new ShowMessagePayload("Ciao"),
                Actor.Operator(opId),
                ct);
        }

        Assert.True(issued.IsIssued);
        await TimerTimeProvider.WaitUntilAsync(() => !agent.Commands.IsEmpty, "ricezione ExecuteCommand");
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Comando consegnato in {sw.Elapsed.TotalMilliseconds:F0} ms (atteso < 2000 ms).");

        Assert.True(agent.Commands.TryDequeue(out var envelope));
        Assert.Equal(issued.CommandId, envelope.CommandId);
        Assert.Equal(CommandType.ShowMessage, envelope.Type);
        var msg = Assert.IsType<ShowMessagePayload>(envelope.Payload);
        Assert.Equal("Ciao", msg.Text);
        Assert.Equal(TestData.T0, envelope.IssuedAt);
        Assert.Equal(TestData.T0.AddSeconds(30), envelope.ExpiresAt);

        var row = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == issued.CommandId, ct));
        Assert.Equal(CommandStatus.Delivered, row.Status);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandIssued && a.TargetId == issued.CommandId.ToString())
            .ToListAsync(ct));
        var entry = Assert.Single(audit);
        Assert.Equal(ActorType.Operator, entry.ActorType);
        Assert.Equal(opId, entry.ActorId);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "NF-06")]
    public async Task Issue_OfflineStation_DeliveredInHello_AndExpiredWhenTimeoutPasses()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        // Caso 1: comando emesso con postazione offline -> Pending -> consegnato in HelloResponse -> Delivered.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1);
        await TransitionStationAsync(factory, enrolled1.StationId, StationState.Ready, ct);

        Guid cmd1Id;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(
                enrolled1.StationId,
                CommandType.ShowMessage,
                new ShowMessagePayload("Bentornato"),
                Actor.Operator(opId),
                ct);
            Assert.True(issued.IsIssued);
            cmd1Id = issued.CommandId!.Value;
        }

        var pendingRow = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmd1Id, ct));
        Assert.Equal(CommandStatus.Pending, pendingRow.Status);

        await using (var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token))
        {
            var hello = await agent1.HelloAsync();
            var delivered = Assert.Single(hello.PendingCommands);
            Assert.Equal(cmd1Id, delivered.CommandId);
            Assert.Equal(CommandType.ShowMessage, delivered.Type);
            Assert.Equal("Bentornato", Assert.IsType<ShowMessagePayload>(delivered.Payload).Text);
        }

        var deliveredRow = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmd1Id, ct));
        Assert.Equal(CommandStatus.Delivered, deliveredRow.Status);

        // Riconnessione con LastExecutedCommandId valorizzato: par. 5.5 ignora LastExecutedCommandId finche' non arriva CommandResult.
        await using (var agent1Again = await FakeAgent.ConnectAsync(factory, enrolled1.Token))
        {
            var hello2 = await agent1Again.Connection.InvokeAsync<HelloResponse>(
                AgentProtocol.ServerMethods.Hello,
                new AgentHello(AgentProtocol.Version, "test-1.0", FakeAgent.DefaultMac, StationState.Ready, null, 0, cmd1Id, 0, TestData.T0),
                ct);
            Assert.Single(hello2.PendingCommands, c => c.CommandId == cmd1Id);
        }

        // Caso 2: comando emesso offline, avanzamento +31 s prima del collegamento -> Expired e assente da HelloResponse.
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, enrolled2.StationId, StationState.Ready, ct);

        Guid cmd2Id;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(
                enrolled2.StationId,
                CommandType.ShowMessage,
                new ShowMessagePayload("Scadra"),
                Actor.Operator(opId),
                ct);
            Assert.True(issued.IsIssued);
            cmd2Id = issued.CommandId!.Value;
        }

        time.Advance(TimeSpan.FromSeconds(31));

        // Attendi che CommandExpiryService esegua il giro di scadenza.
        await TimerTimeProvider.WaitUntilAsync(() =>
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            return db.Commands.AsNoTracking().Any(c => c.Id == cmd2Id && c.Status == CommandStatus.Expired);
        }, "scadenza del comando offline");

        await using (var agent2 = await FakeAgent.ConnectAsync(factory, enrolled2.Token))
        {
            var hello = await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-02");
            Assert.Empty(hello.PendingCommands);
        }

        var expiredRow = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmd2Id, ct));
        Assert.Equal(CommandStatus.Expired, expiredRow.Status);
        Assert.NotNull(expiredRow.CompletedAt);

        var expiredAudit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandExpired && a.TargetId == cmd2Id.ToString())
            .ToListAsync(ct));
        Assert.Single(expiredAudit);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "AG-03")]
    [Trait("Req", "NF-06")]
    public async Task CommandResult_DuplicateIsIdempotent_ForeignIsIgnoredAndAudited_AndErrorCodeIsSanitized()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, enrolled1.StationId, StationState.Ready, ct);
        await TransitionStationAsync(factory, enrolled2.StationId, StationState.Ready, ct);

        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await using var agent2 = await FakeAgent.ConnectAsync(factory, enrolled2.Token);
        await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");
        await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-02");

        Guid cmd1Id;
        Guid cmdBadErrId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            cmd1Id = (await commands.IssueAsync(enrolled1.StationId, CommandType.ShowMessage, new ShowMessagePayload("Uno"), Actor.Operator(opId), ct)).CommandId!.Value;
            cmdBadErrId = (await commands.IssueAsync(enrolled1.StationId, CommandType.ShowMessage, new ShowMessagePayload("Due"), Actor.Operator(opId), ct)).CommandId!.Value;
        }

        // Postazione 2 tenta di rispondere a un comando della postazione 1 -> ignorato + AuditEntry CommandResultForeign.
        await agent2.CommandResultAsync(cmd1Id, CommandOutcome.Succeeded);

        var stillDelivered = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmd1Id, ct));
        Assert.Equal(CommandStatus.Delivered, stillDelivered.Status);

        var foreignAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandResultForeign)
            .ToListAsync(ct));
        var foreignEntry = Assert.Single(foreignAudits);
        Assert.Equal(ActorType.Agent, foreignEntry.ActorType);
        Assert.Equal(enrolled2.StationId, foreignEntry.ActorId);
        Assert.Equal(cmd1Id.ToString(), foreignEntry.TargetId);

        // Postazione 1 manda l'esito due volte -> la seconda e' idempotente (nessun secondo AuditEntry).
        time.Advance(TimeSpan.FromSeconds(2));
        await agent1.CommandResultAsync(cmd1Id, CommandOutcome.Succeeded);
        var firstCompletedAt = (await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmd1Id, ct))).CompletedAt;

        time.Advance(TimeSpan.FromSeconds(3));
        await agent1.CommandResultAsync(cmd1Id, CommandOutcome.Failed, "late-duplicate");

        var afterDuplicate = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmd1Id, ct));
        Assert.Equal(CommandStatus.Succeeded, afterDuplicate.Status);
        Assert.Equal(firstCompletedAt, afterDuplicate.CompletedAt);
        Assert.Null(afterDuplicate.ErrorCode);

        var completedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandCompleted && a.TargetId == cmd1Id.ToString())
            .ToListAsync(ct));
        Assert.Single(completedAudits);

        // ErrorCode con caratteri vietati -> sostituito con "invalid"; Outcome fuori enum -> HubException("malformed").
        await agent1.CommandResultAsync(cmdBadErrId, CommandOutcome.Rejected, "bad code\r\n<script>");
        var badErrRow = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmdBadErrId, ct));
        Assert.Equal(CommandStatus.Rejected, badErrRow.Status);
        Assert.Equal("invalid", badErrRow.ErrorCode);

        var malformed = await Assert.ThrowsAsync<HubException>(() => agent1.CommandResultAsync(cmd1Id, (CommandOutcome)99));
        Assert.Contains(AgentProtocol.Errors.Malformed, malformed.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "WL-05")]
    [Trait("Req", "D-22")]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task ShutdownAndRetryCleanup_ChangeStateOnlyAfterSucceededWithOperatorAsAuthor()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        // Shutdown da Ready -> resta Ready finche' non arriva Succeeded -> Off con autore l'operatore.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await TransitionStationAsync(factory, enrolled1.StationId, StationState.Ready, ct);
        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        Guid shutdownId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(enrolled1.StationId, CommandType.Shutdown, null, Actor.Operator(opId), ct);
            Assert.True(issued.IsIssued);
            shutdownId = issued.CommandId!.Value;
        }

        // Prima dell'esito: la postazione e' ancora Ready.
        var beforeResult = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId, ct));
        Assert.Equal(StationState.Ready, beforeResult.CurrentState);

        await agent1.CommandResultAsync(shutdownId, CommandOutcome.Succeeded);

        var afterShutdown = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId, ct));
        Assert.Equal(StationState.Off, afterShutdown.CurrentState);

        var shutdownEvent = await factory.WithDbAsync(db => db.StationStateEvents.AsNoTracking()
            .Where(e => e.StationId == enrolled1.StationId && e.Trigger == StationTrigger.Shutdown)
            .SingleAsync(ct));
        Assert.Equal(StationState.Ready, shutdownEvent.FromState);
        Assert.Equal(StationState.Off, shutdownEvent.ToState);
        Assert.Equal(ActorType.Operator, shutdownEvent.ActorType);
        Assert.Equal(opId, shutdownEvent.ActorId);

        // RetryCleanup da Blocked -> resta Blocked finche' non arriva Succeeded -> Cleaning con autore l'operatore.
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, enrolled2.StationId, StationState.Blocked, ct);
        await using var agent2 = await FakeAgent.ConnectAsync(factory, enrolled2.Token);
        await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-02");

        Guid retryId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(enrolled2.StationId, CommandType.RetryCleanup, null, Actor.Operator(opId), ct);
            Assert.True(issued.IsIssued);
            retryId = issued.CommandId!.Value;
        }

        Assert.Equal(StationState.Blocked, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled2.StationId, ct))).CurrentState);

        await agent2.CommandResultAsync(retryId, CommandOutcome.Succeeded);

        Assert.Equal(StationState.Cleaning, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled2.StationId, ct))).CurrentState);

        var retryEvent = await factory.WithDbAsync(db => db.StationStateEvents.AsNoTracking()
            .Where(e => e.StationId == enrolled2.StationId && e.Trigger == StationTrigger.RetryCleanup)
            .SingleAsync(ct));
        Assert.Equal(ActorType.Operator, retryEvent.ActorType);
        Assert.Equal(opId, retryEvent.ActorId);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task EnterMaintenanceAndLock_ApplyExpectedEffectsAndRejectWhenStateChanged()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        // 1. Lock in AccessRequested -> Ready (AccessRejected, Q26/D-28); Lock in Ready -> nessun cambio stato.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await TransitionStationAsync(factory, enrolled1.StationId, StationState.AccessRequested, ct);
        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        Guid lockReqId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            lockReqId = (await commands.IssueAsync(enrolled1.StationId, CommandType.Lock, null, Actor.Operator(opId), ct)).CommandId!.Value;
        }

        await agent1.CommandResultAsync(lockReqId, CommandOutcome.Succeeded);
        Assert.Equal(StationState.Ready, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId, ct))).CurrentState);

        var eventsBeforeReadyLock = await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == enrolled1.StationId, ct));
        Guid lockReadyId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            lockReadyId = (await commands.IssueAsync(enrolled1.StationId, CommandType.Lock, null, Actor.Operator(opId), ct)).CommandId!.Value;
        }

        await agent1.CommandResultAsync(lockReadyId, CommandOutcome.Succeeded);
        Assert.Equal(StationState.Ready, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId, ct))).CurrentState);
        Assert.Equal(eventsBeforeReadyLock, await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == enrolled1.StationId, ct)));

        // 2. EnterMaintenance in Ready -> Succeeded -> Maintenance.
        Guid maintId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            maintId = (await commands.IssueAsync(enrolled1.StationId, CommandType.EnterMaintenance, null, Actor.Operator(opId), ct)).CommandId!.Value;
        }

        await agent1.CommandResultAsync(maintId, CommandOutcome.Succeeded);
        Assert.Equal(StationState.Maintenance, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId, ct))).CurrentState);

        // 3. Shutdown emesso in Ready, ma nel frattempo si apre una sessione -> Succeeded completa il comando,
        //    rifiuta la transizione (StateTransitionRejected) e mantiene SessionOpen (par. 5.6).
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, enrolled2.StationId, StationState.Ready, ct);
        await using var agent2 = await FakeAgent.ConnectAsync(factory, enrolled2.Token);
        await agent2.HelloAsync(mac: "AA-BB-CC-DD-EE-02");

        Guid staleShutdownId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            staleShutdownId = (await commands.IssueAsync(enrolled2.StationId, CommandType.Shutdown, null, Actor.Operator(opId), ct)).CommandId!.Value;
            var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            Assert.True((await state.ApplyAsync(enrolled2.StationId, StationTrigger.SessionOpened, Actor.Operator(opId), null, ct)).IsSuccess);
        }

        await agent2.CommandResultAsync(staleShutdownId, CommandOutcome.Succeeded);

        Assert.Equal(StationState.SessionOpen, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled2.StationId, ct))).CurrentState);
        Assert.Single(await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.StateTransitionRejected && a.TargetId == enrolled2.StationId.ToString())
            .ToListAsync(ct)));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "CV-03")]
    [Trait("Req", "D-28")]
    public async Task Lock_InAccessRequested_RejectsPendingRequestAllowsImmediateNewRequestAndRefusesSystemActor()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await TransitionStationAsync(factory, enrolled.StationId, StationState.Ready, ct);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        Guid requestId;
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var created = await sessions.CreateAccessRequestAsync(enrolled.StationId, TestData.T0, ct);
            Assert.True(created.IsOk);
            requestId = created.AccessRequestId!.Value;
        }

        // Lock da Actor.System in AccessRequested rifiutato (AccessRejected richiede Operator).
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var sysLock = await commands.IssueAsync(enrolled.StationId, CommandType.Lock, null, Actor.System, ct);
            Assert.Equal(IssueOutcome.TransitionNotAllowed, sysLock.Outcome);
        }

        // Lock da Operator -> Succeeded chiude la AccessRequest Pending come Rejected e porta in Ready.
        Guid lockCmdId;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            var issued = await commands.IssueAsync(enrolled.StationId, CommandType.Lock, null, Actor.Operator(opId), ct);
            Assert.True(issued.IsIssued);
            lockCmdId = issued.CommandId!.Value;
        }

        await agent.CommandResultAsync(lockCmdId, CommandOutcome.Succeeded);

        Assert.Equal(StationState.Ready, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled.StationId, ct))).CurrentState);
        var request = await factory.WithDbAsync(db => db.AccessRequests.AsNoTracking().SingleAsync(r => r.Id == requestId, ct));
        Assert.Equal(AccessRequestStatus.Rejected, request.Status);
        Assert.Equal(opId, request.HandledBy);
        Assert.NotNull(request.HandledAt);

        var rejectedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.AccessRequestRejected && a.TargetId == requestId.ToString())
            .ToListAsync(ct));
        Assert.Single(rejectedAudits);

        // Una nuova richiesta di accesso riesce subito senza blocco di 5 minuti.
        using (var scope = factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            var retry = await sessions.CreateAccessRequestAsync(enrolled.StationId, TestData.T0.AddSeconds(5), ct);
            Assert.True(retry.IsOk);
        }
    }

    private static async Task TransitionStationAsync(
        UnderdomeServerFactory factory,
        Guid stationId,
        StationState target,
        CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
        await CommandValidationTests.TransitionToAsync(state, stationId, target, ct);
    }
}
