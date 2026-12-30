using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: SC-06, SC-10, AG-03, D-22, NF-06 - piano 076 (I-3), verifica qa indipendente: consegna del payload all'agente
// via SignalR, precondizione con dettagli dell'avviso non leggibili, audit nella stessa transazione del chiamante.
public sealed class QaRetryCleanupSkipTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Alert NewCleanupFailedAlert(Guid stationId, DateTimeOffset createdAt, string? detailsJson) => new()
    {
        Id = Guid.CreateVersion7(createdAt),
        StationId = stationId,
        Type = AlertType.CleanupFailed,
        CreatedAt = createdAt,
        DetailsJson = detailsJson,
    };

    private static string? Details(Guid stationId, string errorCode) =>
        JsonDefaults.Serialize(new { stationId, stationNumber = 1, errorCode });

    // Criteri 1 e 3 (end-to-end server -> agente): il comando con salto arriva all'agente finto con RetryCleanupPayload(true)
    // (discriminatore "RetryCleanup"), quello normale senza payload (agenti non aggiornati, D-15).
    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "SC-06")]
    [Trait("Req", "D-22")]
    public async Task SkipAndNormal_DeliveredToFakeAgent_WithExpectedPayload()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var opId = Guid.CreateVersion7(TestData.T0);

        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        using (var scope = factory.Services.CreateScope())
        {
            var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
            await CommandValidationTests.TransitionToAsync(state, enrolled.StationId, StationState.Blocked, Ct);
        }

        await factory.WithDbAsync(async db =>
        {
            db.Alerts.Add(NewCleanupFailedAlert(enrolled.StationId, TestData.T0.AddMinutes(-1), Details(enrolled.StationId, "profile-redirected")));
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync(localState: StationState.Blocked);

        IssueResult skip;
        IssueResult normal;
        using (var scope = factory.Services.CreateScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
            skip = await commands.IssueAsync(enrolled.StationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(opId), Ct);
            normal = await commands.IssueAsync(enrolled.StationId, CommandType.RetryCleanup, null, Actor.Operator(opId), Ct);
        }

        Assert.True(skip.IsIssued);
        Assert.True(normal.IsIssued);
        await TimerTimeProvider.WaitUntilAsync(() => agent.Commands.Count >= 2, "ricezione dei due RetryCleanup");

        var received = agent.Commands.ToArray();
        var skipEnvelope = Assert.Single(received, e => e.CommandId == skip.CommandId);
        Assert.Equal(CommandType.RetryCleanup, skipEnvelope.Type);
        Assert.Equal(new RetryCleanupPayload(true), Assert.IsType<RetryCleanupPayload>(skipEnvelope.Payload));

        var normalEnvelope = Assert.Single(received, e => e.CommandId == normal.CommandId);
        Assert.Equal(CommandType.RetryCleanup, normalEnvelope.Type);
        Assert.Null(normalEnvelope.Payload);
    }

    // Criterio 3: ultimo avviso CleanupFailed con dettagli non leggibili (JSON non valido, non oggetto, errorCode non stringa)
    // -> skip_not_applicable anche se uno piu' vecchio e' profile-redirected (fallisce chiuso).
    [Theory]
    [Trait("Req", "SC-06")]
    [Trait("Req", "SC-10")]
    [InlineData("non json")]
    [InlineData("[\"profile-redirected\"]")]
    [InlineData("{\"errorCode\":1}")]
    [InlineData("{\"code\":\"profile-redirected\"}")]
    [InlineData("{\"errorCode\":\"PROFILE-REDIRECTED\"}")]
    [InlineData(null)]
    public async Task Skip_LatestAlertDetailsUnreadable_PreconditionFailed(string? latestDetails)
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);
        await using (var seed = testDb.CreateContext())
        {
            seed.Alerts.Add(NewCleanupFailedAlert(stationId, TestData.T0.AddMinutes(-10), Details(stationId, "profile-redirected")));
            seed.Alerts.Add(NewCleanupFailedAlert(stationId, TestData.T0.AddMinutes(-1), latestDetails));
            await seed.SaveChangesAsync(Ct);
        }

        await using var db = testDb.CreateContext();
        var commands = CommandValidationTests.CreateCommandService(db, time);

        var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(Guid.CreateVersion7()), Ct);

        Assert.Equal(IssueOutcome.PreconditionFailed, result.Outcome);
        Assert.Equal(CommandService.SkipNotApplicableReason, result.Reason);
        Assert.Empty(await db.Commands.AsNoTracking().ToListAsync(Ct));
        Assert.Empty(await db.AuditEntries.AsNoTracking().Where(a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped).ToListAsync(Ct));
    }

    // Criterio 5 (piano 076 par. 5.4, "stessa transazione"): con una transazione del chiamante aperta, comando e due voci di
    // audit si salvano o si annullano insieme.
    [Theory]
    [Trait("Req", "NF-06")]
    [Trait("Req", "SC-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Skip_InsideCallerTransaction_CommandAndBothAuditEntriesAtomic(bool commit)
    {
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        var time = new ManualTimeProvider(TestData.T0);
        var stationId = await CommandValidationTests.CreateStationInStateAsync(testDb, 1, StationState.Blocked, time, Ct);
        await using (var seed = testDb.CreateContext())
        {
            seed.Alerts.Add(NewCleanupFailedAlert(stationId, TestData.T0.AddMinutes(-1), Details(stationId, "profile-redirected")));
            await seed.SaveChangesAsync(Ct);
        }

        await using (var db = testDb.CreateContext())
        {
            var commands = CommandValidationTests.CreateCommandService(db, time);
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            var result = await commands.IssueAsync(stationId, CommandType.RetryCleanup, new RetryCleanupPayload(true), Actor.Operator(Guid.CreateVersion7()), Ct);
            Assert.True(result.IsIssued);
            await db.SaveChangesAsync(Ct);
            if (commit)
            {
                await tx.CommitAsync(Ct);
            }
            else
            {
                await tx.RollbackAsync(Ct);
            }
        }

        await using var check = testDb.CreateContext();
        var commandCount = await check.Commands.AsNoTracking().CountAsync(Ct);
        var issuedCount = await check.AuditEntries.AsNoTracking().CountAsync(a => a.Action == AuditActions.CommandIssued, Ct);
        var skippedCount = await check.AuditEntries.AsNoTracking().CountAsync(a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped, Ct);
        var expected = commit ? 1 : 0;
        Assert.Equal((expected, expected, expected), (commandCount, issuedCount, skippedCount));

        if (commit)
        {
            var skipped = await check.AuditEntries.AsNoTracking().SingleAsync(a => a.Action == AuditActions.RetryCleanupRedirectionCheckSkipped, Ct);
            using var details = JsonDocument.Parse(skipped.DetailsJson!);
            var command = await check.Commands.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(command.Id, details.RootElement.GetProperty("commandId").GetGuid());
        }
    }
}
