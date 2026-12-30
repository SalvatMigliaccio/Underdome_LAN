using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: SC-06, SC-10, AG-03, D-22, NF-06 - piano 076 (I-3): "Riprova pulizia" con salto del controllo dei
// reindirizzamenti, solo da Bloccata e solo se l'ultimo avviso CleanupFailed e' profile-redirected; audit dedicato.
public sealed class RetryCleanupSkipRedirectionCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> AddCleanupFailedAlertAsync(
        TestDatabase testDb,
        Guid stationId,
        string errorCode,
        DateTimeOffset createdAt,
        bool acknowledged = false,
        AlertType type = AlertType.CleanupFailed)
    {
        await using var db = testDb.CreateContext();
        var alert = new Alert
        {
            Id = Guid.CreateVersion7(createdAt),
            StationId = stationId,
            Type = type,
            CreatedAt = createdAt,
            AcknowledgedBy = acknowledged ? Guid.CreateVersion7(createdAt) : null,
            AcknowledgedAt = acknowledged ? createdAt.AddSeconds(5) : null,
            DetailsJson = JsonDefaults.Serialize(new { stationId, stationNumber = 1, errorCode }),
        };
        db.Alerts.Add(alert);
        await db.SaveChangesAsync(Ct);
        return alert.Id;
    }

    // Criterio 3 e 5: Blocked + ultimo CleanupFailed profile-redirected (riconosciuto) -> emesso con payload e due voci di audit.
    [Fact]
    [Trait("Req", "SC-06")]
    [Trait("Req", "SC-10")]
    [Trait("Req", "NF-06")]
    public async Task Skip_BlockedWithLastAlertProfileRedirected_IssuesPayloadAndWritesBothAuditEntries()
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var opId = Guid.CreateVersion7(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);
        var alertId = await AddCleanupFailedAlertAsync(testDb, stationId, "profile-redirected", TestData.T0.AddMinutes(-1), acknowledged: true);
        // Un avviso piu' recente di altro tipo non conta.
        await AddCleanupFailedAlertAsync(testDb, stationId, "x", TestData.T0, type: AlertType.StaffCall);

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(opId), Ct);

        Assert.Equal(IssueOutcome.Issued, result.Outcome);
        var command = await db.Commands.AsNoTracking().SingleAsync(c => c.Id == result.CommandId, Ct);
        Assert.Equal(CommandType.RetryCleanup, command.Type);
        Assert.NotNull(command.PayloadJson);
        Assert.Equal(new RetryCleanupPayload(true), JsonSerializer.Deserialize<CommandPayload>(command.PayloadJson, JsonDefaults.Options));
        Assert.Contains("\"kind\":\"RetryCleanup\"", command.PayloadJson, StringComparison.Ordinal);

        var issued = Assert.Single(await db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.CommandIssued).ToListAsync(Ct));
        Assert.Contains("\"skipRedirectionCheck\":true", issued.DetailsJson, StringComparison.Ordinal);
        Assert.Equal(ActorType.Operator, issued.ActorType);
        Assert.Equal(opId, issued.ActorId);

        var skipped = Assert.Single(await db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped)
            .ToListAsync(Ct));
        Assert.Equal(ActorType.Operator, skipped.ActorType);
        Assert.Equal(opId, skipped.ActorId);
        Assert.Equal("Station", skipped.TargetType);
        Assert.Equal(stationId.ToString(), skipped.TargetId);
        Assert.Equal(issued.OccurredAt, skipped.OccurredAt);

        using var details = JsonDocument.Parse(skipped.DetailsJson!);
        Assert.Equal(stationId, details.RootElement.GetProperty("stationId").GetGuid());
        Assert.Equal(1, details.RootElement.GetProperty("stationNumber").GetInt32());
        Assert.Equal(result.CommandId, details.RootElement.GetProperty("commandId").GetGuid());
        Assert.Equal(alertId, details.RootElement.GetProperty("lastCleanupFailedAlertId").GetGuid());
        Assert.Equal(4, details.RootElement.EnumerateObject().Count());
    }

    // Criterio 3: ultimo avviso profile-remnants (uno piu' vecchio profile-redirected) -> skip_not_applicable.
    [Fact]
    [Trait("Req", "SC-06")]
    [Trait("Req", "SC-10")]
    public async Task Skip_LastAlertIsNotProfileRedirected_PreconditionFailedWithoutCommandOrAudit()
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);
        await AddCleanupFailedAlertAsync(testDb, stationId, "profile-redirected", TestData.T0.AddMinutes(-10));
        await AddCleanupFailedAlertAsync(testDb, stationId, "profile-remnants", TestData.T0.AddMinutes(-1));

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(Guid.CreateVersion7()), Ct);

        Assert.Equal(IssueOutcome.PreconditionFailed, result.Outcome);
        Assert.Equal(CommandService.SkipNotApplicableReason, result.Reason);
        Assert.Null(result.CommandId);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(Ct));
        Assert.Empty(await db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.CommandIssued || a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped)
            .ToListAsync(Ct));
    }

    // Criterio 3: Blocked senza avvisi (e un profile-redirected di un'altra postazione non conta) -> skip_not_applicable.
    [Fact]
    [Trait("Req", "SC-06")]
    public async Task Skip_NoCleanupFailedAlertForStation_PreconditionFailed()
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);
        var otherId = await CommandValidationTests.CreateStationInStateAsync(testDb, 2, StationState.Blocked, time, Ct);
        await AddCleanupFailedAlertAsync(testDb, otherId, "profile-redirected", TestData.T0);

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(Guid.CreateVersion7()), Ct);

        Assert.Equal(IssueOutcome.PreconditionFailed, result.Outcome);
        Assert.Equal(CommandService.SkipNotApplicableReason, result.Reason);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(Ct));
    }

    // Criterio 3: fuori da Blocked vale la regola di stato (TransitionNotAllowed), prima della precondizione.
    [Fact]
    [Trait("Req", "SC-06")]
    [Trait("Req", "D-22")]
    public async Task Skip_StationReady_TransitionNotAllowed()
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Ready, time, Ct);
        await AddCleanupFailedAlertAsync(testDb, stationId, "profile-redirected", TestData.T0.AddMinutes(-1));

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(Guid.CreateVersion7()), Ct);

        Assert.Equal(IssueOutcome.TransitionNotAllowed, result.Outcome);
        Assert.Equal(StationState.Ready, result.CurrentState);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(Ct));
    }

    // Criterio 4: RetryCleanupPayload(false) costruito da codice -> Invalid (una sola forma per "controllo attivo");
    // un payload di altro tipo -> Invalid.
    [Fact]
    [Trait("Req", "AG-03")]
    public async Task Payload_FalseOrOtherType_Invalid()
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);
        await AddCleanupFailedAlertAsync(testDb, stationId, "profile-redirected", TestData.T0.AddMinutes(-1));

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var falsePayload = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(false), Actor.Operator(Guid.CreateVersion7()), Ct);
        var otherPayload = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new ShowMessagePayload("x"), Actor.Operator(Guid.CreateVersion7()), Ct);
        var wrongCommand = await commands.IssueAsync(stationId, CommandType.EnterMaintenance, new RetryCleanupPayload(true), Actor.Operator(Guid.CreateVersion7()), Ct);

        Assert.Equal(IssueOutcome.Invalid, falsePayload.Outcome);
        Assert.Equal(IssueOutcome.Invalid, otherPayload.Outcome);
        Assert.Equal(IssueOutcome.Invalid, wrongCommand.Outcome);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(Ct));
    }

    // Criterio 2: senza payload il comportamento resta quello di prima (nessuna precondizione sugli avvisi, payload null,
    // nessuna voce RetryCleanupRedirectionCheckSkipped, CommandIssued senza skipRedirectionCheck).
    [Fact]
    [Trait("Req", "D-22")]
    [Trait("Req", "NF-02")]
    public async Task NoPayload_BlockedWithoutAlerts_IssuedWithNullPayloadAsBefore()
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, null, Actor.Operator(Guid.CreateVersion7()), Ct);

        Assert.True(result.IsIssued);
        var command = await db.Commands.AsNoTracking().SingleAsync(c => c.Id == result.CommandId, Ct);
        Assert.Null(command.PayloadJson);
        var issued = Assert.Single(await db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.CommandIssued).ToListAsync(Ct));
        Assert.DoesNotContain("skipRedirectionCheck", issued.DetailsJson, StringComparison.Ordinal);
        Assert.Empty(await db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped).ToListAsync(Ct));
    }
}
