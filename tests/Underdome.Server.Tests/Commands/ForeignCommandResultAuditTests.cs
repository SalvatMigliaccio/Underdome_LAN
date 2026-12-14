using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Server.Agents;
using Underdome.Server.Agents.Ingestion;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: NF-04, NF-06, NF-09 - limite per postazione sulle righe di audit dei CommandResult estranei (piano 030, par. 5.2).
public sealed class ForeignCommandResultAuditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "NF-04")]
    [Trait("Req", "NF-06")]
    public async Task ForeignResults_OverLimit_SuppressAuditAndLogOncePerWindow_PerStation()
    {
        var time = new ManualTimeProvider(TestData.T0);
        await using var testDb = await TestDatabase.CreateAsync(Ct);
        Guid stationA;
        Guid stationB;
        await using (var seed = testDb.CreateContext())
        {
            stationA = await TestData.AddStationAsync(seed, 1);
            stationB = await TestData.AddStationAsync(seed, 2);
        }

        var logger = new FakeLogger<CommandService>();
        var limiter = new ForeignCommandResultLimiter();

        async Task<CompleteOutcome> CompleteForeignAsync(Guid stationId)
        {
            await using var db = testDb.CreateContext();
            var service = CreateService(db, time, logger, limiter);
            return await service.CompleteAsync(
                stationId,
                new CommandResultMessage(Guid.NewGuid(), CommandOutcome.Succeeded, null),
                Ct);
        }

        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(CompleteOutcome.Foreign, await CompleteForeignAsync(stationA));
        }

        Assert.Equal(CompleteOutcome.Foreign, await CompleteForeignAsync(stationB));

        Assert.Equal(5, await CountForeignAuditAsync(testDb, stationA));
        Assert.Equal(1, await CountForeignAuditAsync(testDb, stationB));

        var records = logger.Collector.GetSnapshot();
        Assert.Equal(5, records.Count(r => r.Id.Name == "CommandResultForeign" && r.Message.Contains(stationA.ToString(), StringComparison.Ordinal)));
        Assert.Equal(1, records.Count(r => r.Id.Name == "CommandResultForeign" && r.Message.Contains(stationB.ToString(), StringComparison.Ordinal)));
        var suppressed = Assert.Single(records, r => r.Id.Name == "CommandResultForeignSuppressed");
        Assert.Contains(stationA.ToString(), suppressed.Message, StringComparison.Ordinal);

        // Finestra successiva: l'audit riprende.
        time.SetUtcNow(TestData.T0.AddSeconds(61));
        Assert.Equal(CompleteOutcome.Foreign, await CompleteForeignAsync(stationA));
        Assert.Equal(6, await CountForeignAuditAsync(testDb, stationA));
        Assert.Single(logger.Collector.GetSnapshot(), r => r.Id.Name == "CommandResultForeignSuppressed");
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("Commands:ForeignResultAuditLimit:PermitLimit", "0")]
    [InlineData("Commands:ForeignResultAuditLimit:WindowSeconds", "0")]
    public void Startup_InvalidForeignResultAuditLimit_RefusedWithEventId1002(string key, string value)
    {
        using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
        Assert.Contains("Commands:ForeignResultAuditLimit", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public void Validator_MissingForeignResultAuditLimitSection_Fails()
    {
        var options = new CommandOptions { DefaultExpirySeconds = 30, SweepIntervalSeconds = 5 };

        var result = new CommandOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Commands:ForeignResultAuditLimit", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public void StationFixedWindowLimiter_ReportsFirstRejectionOnlyOncePerWindow()
    {
        var limiter = new StationFixedWindowLimiter();
        var station = Guid.NewGuid();

        Assert.Equal(new FixedWindowDecision(true, false), limiter.TryAcquire(station, TestData.T0, 1, 60));
        Assert.Equal(new FixedWindowDecision(false, true), limiter.TryAcquire(station, TestData.T0, 1, 60));
        Assert.Equal(new FixedWindowDecision(false, false), limiter.TryAcquire(station, TestData.T0.AddSeconds(30), 1, 60));
        Assert.Equal(new FixedWindowDecision(true, false), limiter.TryAcquire(station, TestData.T0.AddSeconds(60), 1, 60));
        Assert.Equal(new FixedWindowDecision(false, true), limiter.TryAcquire(station, TestData.T0.AddSeconds(61), 1, 60));

        // AgentAlertRateLimiter delega e mantiene l'API booleana (piano 013).
        var alerts = new AgentAlertRateLimiter();
        Assert.True(alerts.TryAcquire(station, TestData.T0, 1, 60));
        Assert.False(alerts.TryAcquire(station, TestData.T0, 1, 60));
    }

    private static async Task<int> CountForeignAuditAsync(TestDatabase testDb, Guid stationId)
    {
        await using var db = testDb.CreateContext();
        return await db.AuditEntries.AsNoTracking()
            .CountAsync(a => a.Action == AuditActions.CommandResultForeign && a.ActorId == stationId, Ct);
    }

    private static CommandService CreateService(UnderdomeDbContext db, TimeProvider time, FakeLogger<CommandService> logger, ForeignCommandResultLimiter limiter)
    {
        var options = new CommandOptions
        {
            DefaultExpirySeconds = 30,
            SweepIntervalSeconds = 5,
            ForeignResultAuditLimit = new ForeignResultAuditLimitOptions { PermitLimit = 5, WindowSeconds = 60 },
        };
        return new CommandService(
            db,
            new StationStateService(db, time, new FakeLogger<StationStateService>()),
            new StationPresenceTracker(),
            new NoopDispatcher(),
            Options.Create(options),
            time,
            logger,
            limiter);
    }

    private sealed class NoopDispatcher : ICommandDispatcher
    {
        public Task<bool> TrySendAsync(Guid stationId, CommandEnvelope envelope, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
    }
}
