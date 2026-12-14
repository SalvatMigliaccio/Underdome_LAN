using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Commands;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Test indipendenti di qa-engineer (piano 011): riconsegna Hello (Pending+Delivered in ordine di IssuedAt,
// esclusione scaduti prima dello sweep, LastExecutedCommandId ignorato), scadenza periodica di Pending e Delivered
// + idempotenza di CommandResult su comando scaduto, input malformati e comando inesistente, sanitizzazione ErrorCode,
// esiti non-Succeeded senza cambi di stato, EnterMaintenance da Off/Blocked, ShowMessage 500/501 e caratteri di controllo,
// matrice completa Lock (Q26/D-28) e CloseApp, dispatcher fallito, CommandOptionsValidator e HostRunner exit code 3.
public sealed class QaCommandsTests
{
    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "NF-02")]
    public async Task Hello_RedeliversPendingAndDeliveredInIssuedAtOrder_IgnoresLastExecutedAndSkipsExpiredBeforeSweep()
    {
        var time = new TimerTimeProvider(TestData.T0);

        // Intervallo sweep lungo: verifichiamo che Hello escluda i comandi scaduti anche PRIMA del passaggio dello sweep.
        await using var factory = AgentTestHost.Create(time, new Dictionary<string, string?>
        {
            ["Commands:SweepIntervalSeconds"] = "3600",
        });
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, enrolled1.StationId, StationState.Ready, ct);
        await TransitionStationAsync(factory, enrolled2.StationId, StationState.Ready, ct);

        Guid expiredDeliveredId;
        Guid deliveredValidId;
        Guid succeededId;
        Guid pending1Id;
        Guid pending2Id;

        await using (var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token))
        {
            await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

            // T0: comando Delivered che scadra' a T0+30s.
            expiredDeliveredId = await IssueAsync(factory, enrolled1.StationId, CommandType.ShowMessage, new ShowMessagePayload("Scade"), opId, ct);

            // T0+1s: comando Delivered completato con Succeeded (non dovra' essere riconsegnato).
            time.Advance(TimeSpan.FromSeconds(1));
            succeededId = await IssueAsync(factory, enrolled1.StationId, CommandType.ShowMessage, new ShowMessagePayload("Fatto"), opId, ct);
            await agent1.CommandResultAsync(succeededId, CommandOutcome.Succeeded);

            // T0+2s: comando Delivered con scadenza lunga (600 s).
            time.Advance(TimeSpan.FromSeconds(1));
            deliveredValidId = await IssueAsync(factory, enrolled1.StationId, CommandType.EnterMaintenance, null, opId, ct);
        }

        // Attendi che la postazione 1 risulti offline prima di emettere i comandi Pending.
        var presence = factory.Services.GetRequiredService<StationPresenceTracker>();
        await TimerTimeProvider.WaitUntilAsync(() => presence.Get(enrolled1.StationId).Connectivity == ConnectivityState.Offline, "disconnessione postazione 1");

        // T0+5s: primo comando Pending (scade a T0+35s).
        time.Advance(TimeSpan.FromSeconds(3));
        pending1Id = await IssueAsync(factory, enrolled1.StationId, CommandType.ShowMessage, new ShowMessagePayload("Pending1"), opId, ct);

        // T0+8s: secondo comando Pending (scade a T0+38s) + comando su postazione 2 (non deve filtrare su postazione 1).
        time.Advance(TimeSpan.FromSeconds(3));
        pending2Id = await IssueAsync(factory, enrolled1.StationId, CommandType.ShowMessage, new ShowMessagePayload("Pending2"), opId, ct);
        _ = await IssueAsync(factory, enrolled2.StationId, CommandType.ShowMessage, new ShowMessagePayload("AltraPostazione"), opId, ct);

        // T0+31s: expiredDeliveredId ha ExpiresAt <= now ma lo sweep non e' ancora passato (stato ancora Delivered su DB).
        time.Advance(TimeSpan.FromSeconds(23));
        var preHelloExpiredRow = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == expiredDeliveredId, ct));
        Assert.Equal(CommandStatus.Delivered, preHelloExpiredRow.Status);

        await using var reconnected = await FakeAgent.ConnectAsync(factory, enrolled1.Token);

        // Passiamo LastExecutedCommandId = deliveredValidId: par. 5.5 impone di ignorarlo per il filtro.
        var hello = await reconnected.Connection.InvokeAsync<HelloResponse>(
            AgentProtocol.ServerMethods.Hello,
            new AgentHello(AgentProtocol.Version, "test-1.0", "AA-BB-CC-DD-EE-01", StationState.Ready, null, 0, deliveredValidId, 0, TestData.T0.AddSeconds(31)),
            ct);

        Assert.Equal(
            [deliveredValidId, pending1Id, pending2Id],
            hello.PendingCommands.Select(c => c.CommandId).ToArray());

        // I due Pending consegnati da Hello sono ora Delivered; il comando scaduto non e' stato toccato da Hello.
        var statuses = await factory.WithDbAsync(db => db.Commands.AsNoTracking()
            .Where(c => c.StationId == enrolled1.StationId)
            .ToDictionaryAsync(c => c.Id, c => c.Status, ct));
        Assert.Equal(CommandStatus.Delivered, statuses[deliveredValidId]);
        Assert.Equal(CommandStatus.Delivered, statuses[pending1Id]);
        Assert.Equal(CommandStatus.Delivered, statuses[pending2Id]);
        Assert.Equal(CommandStatus.Succeeded, statuses[succeededId]);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "NF-06")]
    [Trait("Req", "WL-05")]
    public async Task CommandExpiryService_ExpiresBothPendingAndDelivered_AndLateCommandResultIsIdempotent()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time, new Dictionary<string, string?>
        {
            ["Commands:ExpiryOverridesSeconds:Shutdown"] = "30",
        });
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, enrolled1.StationId, StationState.Ready, ct);
        await TransitionStationAsync(factory, enrolled2.StationId, StationState.Ready, ct);

        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token);
        await agent1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        // Postazione 1 online -> Shutdown diventa Delivered; postazione 2 offline -> ShowMessage resta Pending.
        var deliveredShutdownId = await IssueAsync(factory, enrolled1.StationId, CommandType.Shutdown, null, opId, ct);
        var pendingMsgId = await IssueAsync(factory, enrolled2.StationId, CommandType.ShowMessage, new ShowMessagePayload("Offline"), opId, ct);

        Assert.Equal(CommandStatus.Delivered, (await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == deliveredShutdownId, ct))).Status);
        Assert.Equal(CommandStatus.Pending, (await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == pendingMsgId, ct))).Status);

        // Avanza di 31 s -> lo sweep periodico di CommandExpiryService scade sia il Delivered sia il Pending.
        time.Advance(TimeSpan.FromSeconds(31));
        await TimerTimeProvider.WaitUntilAsync(() =>
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
            return db.Commands.AsNoTracking().Count(c =>
                (c.Id == deliveredShutdownId || c.Id == pendingMsgId) && c.Status == CommandStatus.Expired) == 2;
        }, "scadenza periodica di Pending e Delivered");

        var expiredAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandExpired)
            .Select(a => a.TargetId)
            .ToListAsync(ct));
        Assert.Contains(deliveredShutdownId.ToString(), expiredAudits);
        Assert.Contains(pendingMsgId.ToString(), expiredAudits);

        // Esito Succeeded tardivo sul Shutdown ormai Expired -> idempotente: stato resta Ready, nessun CommandCompleted.
        var eventsBefore = await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == enrolled1.StationId, ct));
        await agent1.CommandResultAsync(deliveredShutdownId, CommandOutcome.Succeeded);

        var cmdAfter = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == deliveredShutdownId, ct));
        Assert.Equal(CommandStatus.Expired, cmdAfter.Status);
        Assert.NotNull(cmdAfter.CompletedAt);

        var stationAfter = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId, ct));
        Assert.Equal(StationState.Ready, stationAfter.CurrentState);
        Assert.Equal(eventsBefore, await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == enrolled1.StationId, ct)));

        var completedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandCompleted && a.TargetId == deliveredShutdownId.ToString())
            .ToListAsync(ct));
        Assert.Empty(completedAudits);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "AG-03")]
    public async Task CommandResult_BeforeHelloNullOrInvalidOutcome_ThrowsExpectedHubException()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        // Prima di Hello -> hello-required.
        var beforeHello = await Assert.ThrowsAsync<HubException>(() => agent.CommandResultAsync(Guid.CreateVersion7(), CommandOutcome.Succeeded));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, beforeHello.Message, StringComparison.Ordinal);

        await agent.HelloAsync();

        // result == null -> malformed.
        var nullErr = await Assert.ThrowsAsync<HubException>(() =>
            agent.Connection.InvokeAsync(AgentProtocol.ServerMethods.CommandResult, (CommandResultMessage?)null, ct));
        Assert.Contains(AgentProtocol.Errors.Malformed, nullErr.Message, StringComparison.Ordinal);

        // Outcome non definito (positivo e negativo) -> malformed.
        var highOutcome = await Assert.ThrowsAsync<HubException>(() => agent.CommandResultAsync(Guid.CreateVersion7(), (CommandOutcome)99));
        Assert.Contains(AgentProtocol.Errors.Malformed, highOutcome.Message, StringComparison.Ordinal);

        var negOutcome = await Assert.ThrowsAsync<HubException>(() => agent.CommandResultAsync(Guid.CreateVersion7(), (CommandOutcome)(-1)));
        Assert.Contains(AgentProtocol.Errors.Malformed, negOutcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task CommandResult_NonExistentCommand_IgnoredAndAuditedAsForeign()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var missingId = Guid.CreateVersion7(TestData.T0);
        await agent.CommandResultAsync(missingId, CommandOutcome.Succeeded);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandResultForeign && a.TargetId == missingId.ToString())
            .SingleAsync(ct));
        Assert.Equal(ActorType.Agent, audit.ActorType);
        Assert.Equal(enrolled.StationId, audit.ActorId);
        Assert.Contains("\"commandExists\":false", audit.DetailsJson, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [Trait("Req", "AG-03")]
    [InlineData(null, null)]
    [InlineData("E_01.Test-Code", "E_01.Test-Code")]
    [InlineData("exact64", "exact64")]
    [InlineData("over65", "invalid")]
    [InlineData("", "invalid")]
    [InlineData("bad\r\nline", "invalid")]
    [InlineData("\u001b[31mred\u001b[0m", "invalid")]
    [InlineData("has space", "invalid")]
    [InlineData("path/slash", "invalid")]
    public async Task CommandResult_ErrorCodeSanitization_RespectsLengthAndAllowedCharset(string? kind, string? expectedKind)
    {
        var input = kind switch
        {
            "exact64" => new string('A', 60) + "_.-9",
            "over65" => new string('A', 65),
            _ => kind,
        };
        var expected = expectedKind == "exact64" ? input : expectedKind;

        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await TransitionStationAsync(factory, enrolled.StationId, StationState.Ready, ct);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var cmdId = await IssueAsync(factory, enrolled.StationId, CommandType.ShowMessage, new ShowMessagePayload("Test"), opId, ct);
        await agent.CommandResultAsync(cmdId, CommandOutcome.Failed, input);

        var row = await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == cmdId, ct));
        Assert.Equal(CommandStatus.Failed, row.Status);
        Assert.Equal(expected, row.ErrorCode);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.Action == AuditActions.CommandCompleted && a.TargetId == cmdId.ToString(), ct));
        if (expected is not null)
        {
            Assert.Contains($"\"errorCode\":\"{expected}\"", audit.DetailsJson, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("\"errorCode\":null", audit.DetailsJson, StringComparison.Ordinal);
        }
    }

    [Theory]
    [Trait("Req", "WL-05")]
    [Trait("Req", "D-22")]
    [Trait("Req", "AG-03")]
    [InlineData(CommandOutcome.Failed, CommandStatus.Failed)]
    [InlineData(CommandOutcome.Rejected, CommandStatus.Rejected)]
    [InlineData(CommandOutcome.Expired, CommandStatus.Expired)]
    public async Task CommandResult_NonSucceededOutcomes_NeverChangeStationState(CommandOutcome outcome, CommandStatus expectedStatus)
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        // 1. Shutdown in Ready -> fallito/rifiutato/scaduto -> resta Ready.
        var s1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        await TransitionStationAsync(factory, s1.StationId, StationState.Ready, ct);
        await using var a1 = await FakeAgent.ConnectAsync(factory, s1.Token);
        await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01");

        var eventsBefore1 = await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == s1.StationId, ct));
        var shutdownId = await IssueAsync(factory, s1.StationId, CommandType.Shutdown, null, opId, ct);
        await a1.CommandResultAsync(shutdownId, outcome, "err_code");

        Assert.Equal(StationState.Ready, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == s1.StationId, ct))).CurrentState);
        Assert.Equal(expectedStatus, (await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == shutdownId, ct))).Status);
        Assert.Equal(eventsBefore1, await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == s1.StationId, ct)));

        // 2. RetryCleanup in Blocked -> fallito/rifiutato/scaduto -> resta Blocked.
        var s2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        await TransitionStationAsync(factory, s2.StationId, StationState.Blocked, ct);
        await using var a2 = await FakeAgent.ConnectAsync(factory, s2.Token);
        await a2.HelloAsync(mac: "AA-BB-CC-DD-EE-02");

        var eventsBefore2 = await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == s2.StationId, ct));
        var retryId = await IssueAsync(factory, s2.StationId, CommandType.RetryCleanup, null, opId, ct);
        await a2.CommandResultAsync(retryId, outcome, "cleanup_err");

        Assert.Equal(StationState.Blocked, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == s2.StationId, ct))).CurrentState);
        Assert.Equal(expectedStatus, (await factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == retryId, ct))).Status);
        Assert.Equal(eventsBefore2, await factory.WithDbAsync(db => db.StationStateEvents.CountAsync(e => e.StationId == s2.StationId, ct)));

        // 3. Lock in AccessRequested -> fallito/rifiutato/scaduto -> resta AccessRequested.
        var s3 = await FakeAgent.EnrollAsync(factory, 3, "AA-BB-CC-DD-EE-03");
        await TransitionStationAsync(factory, s3.StationId, StationState.AccessRequested, ct);
        await using var a3 = await FakeAgent.ConnectAsync(factory, s3.Token);
        await a3.HelloAsync(mac: "AA-BB-CC-DD-EE-03");

        var lockId = await IssueAsync(factory, s3.StationId, CommandType.Lock, null, opId, ct);
        await a3.CommandResultAsync(lockId, outcome, "lock_err");

        Assert.Equal(StationState.AccessRequested, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == s3.StationId, ct))).CurrentState);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "D-22")]
    [Trait("Req", "CV-01")]
    public async Task EnterMaintenance_FromOffDoesNotApplyTrigger_AndFromBlockedTransitionsWithOperator()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var ct = TestContext.Current.CancellationToken;
        var opId = Guid.CreateVersion7(TestData.T0);

        // 1. EnterMaintenance emesso in Off -> Succeeded mentre ancora Off: NON applica il trigger ne' registra rifiuti (par. 5.3).
        var s1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01");
        var maintFromOffId = await IssueAsync(factory, s1.StationId, CommandType.EnterMaintenance, null, opId, ct);

        await using (var a1 = await FakeAgent.ConnectAsync(factory, s1.Token))
        {
            var hello = await a1.HelloAsync(mac: "AA-BB-CC-DD-EE-01", localState: StationState.Off);
            Assert.Single(hello.PendingCommands, c => c.CommandId == maintFromOffId);

            await a1.CommandResultAsync(maintFromOffId, CommandOutcome.Succeeded);
        }

        Assert.Equal(StationState.Off, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == s1.StationId, ct))).CurrentState);
        Assert.Empty(await factory.WithDbAsync(db => db.StationStateEvents.AsNoTracking().Where(e => e.StationId == s1.StationId).ToListAsync(ct)));
        Assert.Empty(await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.StateTransitionRejected && a.TargetId == s1.StationId.ToString())
            .ToListAsync(ct)));

        // 2. EnterMaintenance emesso in Off, poi la postazione entra in Maintenance via BootCompletedMaintenance, poi arriva Succeeded -> nessun rifiuto spurio.
        var s2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02");
        var maintBootId = await IssueAsync(factory, s2.StationId, CommandType.EnterMaintenance, null, opId, ct);

        using (var scope = factory.Services.CreateScope())
        {
            var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            Assert.True((await state.ApplyAsync(s2.StationId, StationTrigger.AgentStarted, Actor.Agent(s2.StationId), null, ct)).IsSuccess);
            Assert.True((await state.ApplyAsync(s2.StationId, StationTrigger.BootCompletedMaintenance, Actor.Agent(s2.StationId), null, ct)).IsSuccess);
        }

        await using (var a2 = await FakeAgent.ConnectAsync(factory, s2.Token))
        {
            await a2.HelloAsync(mac: "AA-BB-CC-DD-EE-02", localState: StationState.Maintenance);
            await a2.CommandResultAsync(maintBootId, CommandOutcome.Succeeded);
        }

        Assert.Equal(StationState.Maintenance, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == s2.StationId, ct))).CurrentState);
        Assert.Empty(await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.StateTransitionRejected && a.TargetId == s2.StationId.ToString())
            .ToListAsync(ct)));

        // 3. EnterMaintenance emesso in Blocked da Operatore -> Succeeded -> Maintenance con autore l'operatore (D-22).
        var s3 = await FakeAgent.EnrollAsync(factory, 3, "AA-BB-CC-DD-EE-03");
        await TransitionStationAsync(factory, s3.StationId, StationState.Blocked, ct);
        await using (var a3 = await FakeAgent.ConnectAsync(factory, s3.Token))
        {
            await a3.HelloAsync(mac: "AA-BB-CC-DD-EE-03", localState: StationState.Blocked);
            var maintBlockedId = await IssueAsync(factory, s3.StationId, CommandType.EnterMaintenance, null, opId, ct);
            await a3.CommandResultAsync(maintBlockedId, CommandOutcome.Succeeded);
        }

        Assert.Equal(StationState.Maintenance, (await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == s3.StationId, ct))).CurrentState);
        var maintEvent = await factory.WithDbAsync(db => db.StationStateEvents.AsNoTracking()
            .SingleAsync(e => e.StationId == s3.StationId && e.Trigger == StationTrigger.EnterMaintenance, ct));
        Assert.Equal(StationState.Blocked, maintEvent.FromState);
        Assert.Equal(StationState.Maintenance, maintEvent.ToState);
        Assert.Equal(ActorType.Operator, maintEvent.ActorType);
        Assert.Equal(opId, maintEvent.ActorId);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task ShowMessage_Exact500CharsAllowed_501EmptyWhitespaceAndControlCharsRejected()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Ready, time, ct);

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time);

        // Esattamente 1 e 500 caratteri -> ammessi e deserializzati intatti in GetDeliverableAsync.
        var text500 = new string('M', 500);
        var ok1 = await commands.IssueAsync(stationId, CommandType.ShowMessage, new ShowMessagePayload("X"), Actor.Operator(opId), ct);
        time.SetUtcNow(TestData.T0.AddSeconds(1));
        var ok500 = await commands.IssueAsync(stationId, CommandType.ShowMessage, new ShowMessagePayload(text500), Actor.Operator(opId), ct);
        Assert.True(ok1.IsIssued);
        Assert.True(ok500.IsIssued);

        var deliverable = await commands.GetDeliverableAsync(stationId, ct);
        Assert.Equal(2, deliverable.Count);
        Assert.Equal("X", Assert.IsType<ShowMessagePayload>(deliverable[0].Payload).Text);
        Assert.Equal(text500, Assert.IsType<ShowMessagePayload>(deliverable[1].Payload).Text);

        // 501 caratteri, vuoto, whitespace, null, caratteri di controllo (\n, \r, \t, \u0007, \u001b, \0) -> rifiutati.
        string[] invalidTexts =
        [
            new string('M', 501),
            string.Empty,
            "   ",
            null!,
            "a\nb",
            "a\rb",
            "a\tb",
            "a\u0007b",
            "a\u001bb",
            "a\0b",
        ];

        foreach (var bad in invalidTexts)
        {
            var res = await commands.IssueAsync(stationId, CommandType.ShowMessage, new ShowMessagePayload(bad), Actor.Operator(opId), ct);
            Assert.Equal(IssueOutcome.Invalid, res.Outcome);
        }

        Assert.Equal(2, await db.Commands.CountAsync(ct));
    }

    [Theory]
    [Trait("Req", "AG-03")]
    [Trait("Req", "D-28")]
    [InlineData(StationState.Off, false)]
    [InlineData(StationState.Booting, false)]
    [InlineData(StationState.Cleaning, false)]
    [InlineData(StationState.Blocked, false)]
    [InlineData(StationState.Ready, true)]
    [InlineData(StationState.AccessRequested, true)]
    [InlineData(StationState.SessionOpen, false)]
    [InlineData(StationState.InGame, false)]
    [InlineData(StationState.Closing, false)]
    [InlineData(StationState.Maintenance, false)]
    public async Task Lock_CompleteStateMatrix_AllowedOnlyInReadyAndAccessRequested(StationState state, bool expectedAllowed)
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, state, time, ct);

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time);

        var res = await commands.IssueAsync(stationId, CommandType.Lock, null, Actor.Operator(opId), ct);

        if (expectedAllowed)
        {
            Assert.True(res.IsIssued);
            Assert.Single(await db.Commands.AsNoTracking().ToListAsync(ct));
        }
        else
        {
            Assert.Equal(IssueOutcome.TransitionNotAllowed, res.Outcome);
            Assert.Equal(state, res.CurrentState);
            Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(ct));
        }
    }

    [Theory]
    [Trait("Req", "AG-03")]
    [InlineData(StationState.Off, false)]
    [InlineData(StationState.Booting, false)]
    [InlineData(StationState.Cleaning, false)]
    [InlineData(StationState.Blocked, false)]
    [InlineData(StationState.Ready, false)]
    [InlineData(StationState.AccessRequested, false)]
    [InlineData(StationState.SessionOpen, true)]
    [InlineData(StationState.InGame, true)]
    [InlineData(StationState.Closing, false)]
    [InlineData(StationState.Maintenance, true)]
    public async Task CloseApp_CompleteStateMatrixAndPayloadRoundTrip(StationState state, bool expectedAllowed)
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, state, time, ct);

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time);
        var itemId = Guid.CreateVersion7(TestData.T0);

        var res = await commands.IssueAsync(stationId, CommandType.CloseApp, new CloseAppPayload(itemId), Actor.Operator(opId), ct);

        if (expectedAllowed)
        {
            Assert.True(res.IsIssued);
            var env = Assert.Single(await commands.GetDeliverableAsync(stationId, ct));
            Assert.Equal(itemId, Assert.IsType<CloseAppPayload>(env.Payload).CatalogItemId);
        }
        else
        {
            Assert.Equal(IssueOutcome.TransitionNotAllowed, res.Outcome);
            Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(ct));
        }
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "WL-05")]
    public async Task RestartAndExitMaintenance_SucceededLeavesStateUnchanged_AndDispatchFailureLeavesPending()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;

        var readyStation = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Ready, time, ct);
        var maintStation = await CommandValidationTests.CreateStationInStateAsync(testDb, 2, StationState.Maintenance, time, ct);

        var presence = new StationPresenceTracker();
        presence.MarkOnline(readyStation, TestData.T0);
        presence.MarkOnline(maintStation, TestData.T0);

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time, presence: presence, dispatcher: new FailingDispatcher());

        // Dispatcher fallisce anche con postazione Online -> comando resta Pending (riconsegnabile su Hello).
        var restart = await commands.IssueAsync(readyStation, CommandType.Restart, null, Actor.Operator(opId), ct);
        Assert.True(restart.IsIssued);
        var restartRow = await db.Commands.AsNoTracking().SingleAsync(c => c.Id == restart.CommandId, ct);
        Assert.Equal(CommandStatus.Pending, restartRow.Status);

        // Succeeded su Restart non cambia stato.
        var restartEventsBefore = await db.StationStateEvents.CountAsync(e => e.StationId == readyStation, ct);
        Assert.Equal(CompleteOutcome.Completed, await commands.CompleteAsync(readyStation, new CommandResultMessage(restart.CommandId!.Value, CommandOutcome.Succeeded, null), ct));
        Assert.Equal(StationState.Ready, (await db.Stations.AsNoTracking().SingleAsync(s => s.Id == readyStation, ct)).CurrentState);
        Assert.Equal(restartEventsBefore, await db.StationStateEvents.CountAsync(e => e.StationId == readyStation, ct));

        // Succeeded su ExitMaintenance non cambia stato (lo fara' l'evento MaintenanceCompleted del piano 013).
        var exitMaint = await commands.IssueAsync(maintStation, CommandType.ExitMaintenance, null, Actor.Operator(opId), ct);
        Assert.True(exitMaint.IsIssued);
        var maintEventsBefore = await db.StationStateEvents.CountAsync(e => e.StationId == maintStation, ct);
        Assert.Equal(CompleteOutcome.Completed, await commands.CompleteAsync(maintStation, new CommandResultMessage(exitMaint.CommandId!.Value, CommandOutcome.Succeeded, null), ct));
        Assert.Equal(StationState.Maintenance, (await db.Stations.AsNoTracking().SingleAsync(s => s.Id == maintStation, ct)).CurrentState);
        Assert.Equal(maintEventsBefore, await db.StationStateEvents.CountAsync(e => e.StationId == maintStation, ct));
    }

    [Fact]
    [Trait("Req", "AG-03")]
    public async Task Issue_UndefinedCommandTypeOrPayloadOnNoPayloadCommand_ReturnsInvalid()
    {
        await using var testDb = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var ct = TestContext.Current.CancellationToken;
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Ready, time, ct);

        await using var db = testDb.CreateContext();
        var commands = CreateCommandService(db, time);

        Assert.Equal(IssueOutcome.Invalid, (await commands.IssueAsync(stationId, (CommandType)999, null, Actor.Operator(opId), ct)).Outcome);
        Assert.Equal(IssueOutcome.Invalid, (await commands.IssueAsync(stationId, CommandType.Lock, new ShowMessagePayload("no"), Actor.Operator(opId), ct)).Outcome);
        Assert.Equal(IssueOutcome.Invalid, (await commands.IssueAsync(stationId, CommandType.EnterMaintenance, new ShowMessagePayload("no"), Actor.Operator(opId), ct)).Outcome);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(ct));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void CommandOptionsValidator_ChecksUpperBoundsNegativesAndCaseInsensitiveKeys()
    {
        var validator = new CommandOptionsValidator();

        var validLowercase = new CommandOptions
        {
            DefaultExpirySeconds = 30,
            SweepIntervalSeconds = 5,
            ExpiryOverridesSeconds = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["shutdown"] = 120,
            },
            ForeignResultAuditLimit = new ForeignResultAuditLimitOptions { PermitLimit = 5, WindowSeconds = 60 },
        };
        Assert.True(validator.Validate(null, validLowercase).Succeeded);
        Assert.Equal(TimeSpan.FromSeconds(120), validLowercase.GetExpiry(CommandType.Shutdown));

        Assert.True(validator.Validate(null, new CommandOptions { DefaultExpirySeconds = CommandOptionsValidator.MaxExpirySeconds + 1, SweepIntervalSeconds = 5 }).Failed);
        Assert.True(validator.Validate(null, new CommandOptions { DefaultExpirySeconds = 30, SweepIntervalSeconds = CommandOptionsValidator.MaxSweepIntervalSeconds + 1 }).Failed);
        Assert.True(validator.Validate(null, new CommandOptions { DefaultExpirySeconds = -1, SweepIntervalSeconds = 5 }).Failed);
        Assert.True(validator.Validate(null, new CommandOptions
        {
            DefaultExpirySeconds = 30,
            SweepIntervalSeconds = 5,
            ExpiryOverridesSeconds = new Dictionary<string, int> { ["Shutdown"] = CommandOptionsValidator.MaxExpirySeconds + 1 },
        }).Failed);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    [Trait("Req", "D-30")]
    public async Task HostRunner_InvalidCommandOptions_ReturnsExitCode3AndLogsCritical1002()
    {
        var root = Path.Combine(Path.GetTempPath(), "underdome-tests", "cmd-opts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var logs = new FakeLogCollector();
        using var cert = CreateSelfSignedCert();

        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development,
                ContentRootPath = root,
            });
            builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0",
                ["Storage:DataDirectory"] = Path.Combine(root, "data"),
                ["Storage:RestrictAcl"] = "false",
                ["Commands:DefaultExpirySeconds"] = "0",
            });
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new FakeLoggerProvider(logs));
            builder.WebHost.ConfigureKestrel(k => k.ConfigureHttpsDefaults(h => h.ServerCertificate = cert));
            builder.Services.AddUnderdomeHosting(builder.Configuration);
            builder.Services.AddUnderdomePersistence(builder.Configuration);
            builder.Services.AddUnderdomeAgents(builder.Configuration);
            builder.Services.AddUnderdomeStationsAndCommands(builder.Configuration);

            var app = builder.Build();
            var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

            Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
            var record = Assert.Single(logs.GetSnapshot(), r => r.Id.Id == 1002);
            Assert.Equal(LogLevel.Critical, record.Level);
            Assert.Contains("Commands:DefaultExpirySeconds", record.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static async Task<Guid> IssueAsync(
        UnderdomeServerFactory factory,
        Guid stationId,
        CommandType type,
        CommandPayload? payload,
        Guid operatorId,
        CancellationToken ct)
    {
        using var scope = factory.Services.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
        var result = await commands.IssueAsync(stationId, type, payload, Actor.Operator(operatorId), ct);
        Assert.True(result.IsIssued, $"Emissione {type} fallita: {result.Outcome} ({result.Reason})");
        return result.CommandId!.Value;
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

    private static CommandService CreateCommandService(
        UnderdomeDbContext db,
        TimeProvider time,
        StationPresenceTracker? presence = null,
        ICommandDispatcher? dispatcher = null)
    {
        var opts = new CommandOptions
        {
            DefaultExpirySeconds = 30,
            SweepIntervalSeconds = 5,
            ExpiryOverridesSeconds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Shutdown"] = 600,
                ["EnterMaintenance"] = 600,
                ["Restart"] = 600,
                ["BeginCleanup"] = 600,
            },
            ForeignResultAuditLimit = new ForeignResultAuditLimitOptions { PermitLimit = 5, WindowSeconds = 60 },
        };
        var stateService = new StationStateService(db, time, new FakeLogger<StationStateService>());
        return new CommandService(
            db,
            stateService,
            presence ?? new StationPresenceTracker(),
            dispatcher ?? new FailingDispatcher(),
            Options.Create(opts),
            time,
            new FakeLogger<CommandService>(),
            new ForeignCommandResultLimiter());
    }

    private static X509Certificate2 CreateSelfSignedCert()
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    private sealed class FailingDispatcher : ICommandDispatcher
    {
        public Task<bool> TrySendAsync(Guid stationId, CommandEnvelope envelope, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }
}
