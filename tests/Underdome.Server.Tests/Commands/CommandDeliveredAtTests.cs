using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Commands;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Stations;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Sessions;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Commands;

// Req: NF-06, TR-04, AG-03, NF-09, NF-04 - piano 056, criteri 4-6: DeliveredAt alla prima consegna riuscita,
// opzione Agents:RetryCleanupExpiredGraceSeconds validata, migrazione AddCommandDeliveredAt senza perdita di dati.
public sealed class CommandDeliveredAtTests
{
    private const string PanelSessionsMigrationId = "20261214182517_AddPanelSessions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid OperatorId = Guid.Parse("0193a000-0000-7000-8000-0000000000bb");

    // ---------------------------------------------------------------- Criterio 4

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "AG-03")]
    public async Task Issue_OnlineStation_SetsDeliveredAtToIssueTime()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await TransitionAsync(factory, enrolled.StationId, StationState.Ready);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        time.Advance(TimeSpan.FromSeconds(3));
        var issuedAt = time.GetUtcNow();
        var commandId = await IssueAsync(factory, enrolled.StationId);

        var row = await CommandAsync(factory, commandId);
        Assert.Equal(CommandStatus.Delivered, row.Status);
        Assert.Equal(issuedAt, row.DeliveredAt);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "AG-03")]
    public async Task TryDispatch_AfterCommit_SetsDeliveredAt()
    {
        // TryDispatchAsync e' interno: lo si esercita dall'apertura della sessione, che emette il comando nella
        // transazione (resta Pending) e lo invia con TryDispatchAsync dopo il commit.
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = SessionTestHelpers.CreateHost(time);
        var (stationId, agent) = await SessionTestHelpers.PrepareOnlineReadyStationAsync(factory, 1, Ct);
        await using var _ = agent;

        time.Advance(TimeSpan.FromSeconds(4));
        var dispatchedAt = time.GetUtcNow();
        var open = await SessionTestHelpers.WithSessionsAsync(factory, s => s.OpenSessionAsync(stationId, Actor.Operator(OperatorId), Ct));
        Assert.True(open.IsOk);

        var rows = await factory.WithDbAsync(db => db.Commands.AsNoTracking()
            .Where(c => c.StationId == stationId && c.IssuedAt == dispatchedAt)
            .ToListAsync(Ct));
        var row = Assert.Single(rows);
        Assert.Equal(CommandStatus.Delivered, row.Status);
        Assert.Equal(dispatchedAt, row.DeliveredAt);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "TR-04")]
    public async Task MarkDelivered_Twice_KeepsFirstDeliveredAt_FinalStateUntouched_LegacyDeliveredFilled()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);

        var now = time.GetUtcNow();
        var pending = await InsertAsync(factory, enrolled.StationId, CommandStatus.Pending, now);
        var succeeded = await InsertAsync(factory, enrolled.StationId, CommandStatus.Succeeded, now);
        var legacyDelivered = await InsertAsync(factory, enrolled.StationId, CommandStatus.Delivered, now);

        time.Advance(TimeSpan.FromSeconds(2));
        var first = time.GetUtcNow();
        await MarkDeliveredAsync(factory, pending, succeeded, legacyDelivered);

        time.Advance(TimeSpan.FromSeconds(7));
        await MarkDeliveredAsync(factory, pending, succeeded, legacyDelivered);

        var pendingRow = await CommandAsync(factory, pending);
        Assert.Equal(CommandStatus.Delivered, pendingRow.Status);
        Assert.Equal(first, pendingRow.DeliveredAt);

        var succeededRow = await CommandAsync(factory, succeeded);
        Assert.Equal(CommandStatus.Succeeded, succeededRow.Status);
        Assert.Null(succeededRow.DeliveredAt);

        // Riga Delivered senza DeliveredAt (comando precedente alla migrazione): la prima consegna successiva la valorizza.
        var legacyRow = await CommandAsync(factory, legacyDelivered);
        Assert.Equal(CommandStatus.Delivered, legacyRow.Status);
        Assert.Equal(first, legacyRow.DeliveredAt);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "NF-06")]
    public async Task Hello_RedeliversPending_SetsDeliveredAt_UnchangedOnLaterHello()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await TransitionAsync(factory, enrolled.StationId, StationState.Ready);

        var commandId = await IssueAsync(factory, enrolled.StationId);
        var pendingRow = await CommandAsync(factory, commandId);
        Assert.Equal(CommandStatus.Pending, pendingRow.Status);
        Assert.Null(pendingRow.DeliveredAt);

        time.Advance(TimeSpan.FromSeconds(5));
        var firstHelloAt = time.GetUtcNow();
        await using (var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            var hello = await agent.HelloAsync();
            Assert.Single(hello.PendingCommands, c => c.CommandId == commandId);
        }

        var deliveredRow = await CommandAsync(factory, commandId);
        Assert.Equal(CommandStatus.Delivered, deliveredRow.Status);
        Assert.Equal(firstHelloAt, deliveredRow.DeliveredAt);

        time.Advance(TimeSpan.FromSeconds(5));
        await using (var again = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            var hello = await again.HelloAsync();
            Assert.Single(hello.PendingCommands, c => c.CommandId == commandId);
        }

        Assert.Equal(firstHelloAt, (await CommandAsync(factory, commandId)).DeliveredAt);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    [Trait("Req", "TR-04")]
    public async Task ExpireDue_KeepsDeliveredAt()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 1);
        await TransitionAsync(factory, enrolled.StationId, StationState.Ready);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var deliveredAt = time.GetUtcNow();
        var commandId = await IssueAsync(factory, enrolled.StationId);
        time.Advance(TimeSpan.FromSeconds(31));
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICommandService>().ExpireDueAsync(Ct);
        }

        var row = await CommandAsync(factory, commandId);
        Assert.Equal(CommandStatus.Expired, row.Status);
        Assert.Equal(deliveredAt, row.DeliveredAt);
    }

    // ---------------------------------------------------------------- Criterio 5

    [Theory]
    [InlineData("-1")]
    [InlineData("601")]
    [Trait("Req", "NF-09")]
    public async Task Startup_RetryCleanupExpiredGraceOutOfRange_IsRefusedWithExitCode3(string value)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Agents:RetryCleanupExpiredGraceSeconds"] = value,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("600")]
    [Trait("Req", "NF-09")]
    public async Task Startup_RetryCleanupExpiredGraceInRange_Starts(string value)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Agents:RetryCleanupExpiredGraceSeconds"] = value,
        });

        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Underdome.Server.Agents.AgentOptions>>().Value;
        Assert.Equal(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), options.RetryCleanupExpiredGraceSeconds);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task DefaultConfiguration_RetryCleanupExpiredGraceIs60()
    {
        await using var factory = new UnderdomeServerFactory();

        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Underdome.Server.Agents.AgentOptions>>().Value;
        Assert.Equal(60, options.RetryCleanupExpiredGraceSeconds);
    }

    // ---------------------------------------------------------------- Criterio 6

    [Fact]
    [Trait("Req", "NF-04")]
    [Trait("Req", "SV-02")]
    public async Task Migration_FromPanelSessionsSchema_AddsNullDeliveredAt_KeepsExistingCommand()
    {
        using var dir = new TempDirectory("delivered-at-mig");
        var dbFile = dir.Combine("underdome.db");
        var options = new DbContextOptionsBuilder<UnderdomeDbContext>()
            .UseSqlite(DatabaseLocation.BuildConnectionString(dbFile))
            .Options;

        var profileId = Guid.CreateVersion7(TestData.T0);
        var stationId = Guid.CreateVersion7(TestData.T0.AddSeconds(1));
        var commandId = Guid.CreateVersion7(TestData.T0.AddSeconds(2));
        var issuedTicks = TestData.T0.UtcTicks;
        var expiresTicks = TestData.T0.AddSeconds(30).UtcTicks;

        try
        {
            await using (var ctx = new UnderdomeDbContext(options))
            {
                await ctx.Database.GetService<IMigrator>().MigrateAsync(PanelSessionsMigrationId, Ct);
            }

            var pId = profileId.ToString("D").ToUpperInvariant();
            var stId = stationId.ToString("D").ToUpperInvariant();
            var cId = commandId.ToString("D").ToUpperInvariant();
            var opId = OperatorId.ToString("D").ToUpperInvariant();
            await SqliteTestHelpers.ExecuteAsync(
                dbFile,
                $$"""
                INSERT INTO StationProfiles (Id, Name, OverlayCombo, ExcludedInputDevicesJson)
                VALUES ('{{pId}}', 'Normale', 'Select+Start', '[]');

                INSERT INTO Stations (Id, Number, DisplayName, ProfileId, LastAgentSequence, IsEnabled, CurrentState, StateVersion)
                VALUES ('{{stId}}', 1, 'Postazione 1', '{{pId}}', 0, 1, 'Blocked', 0);

                INSERT INTO Commands (Id, StationId, Type, PayloadJson, IssuedAt, ExpiresAt, IssuedBy, Status, CompletedAt, ErrorCode)
                VALUES ('{{cId}}', '{{stId}}', 'RetryCleanup', NULL, {{issuedTicks}}, {{expiresTicks}}, '{{opId}}', 'Expired', {{expiresTicks}}, NULL);
                """);

            var before = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM pragma_table_info('Commands')");
            Assert.DoesNotContain("DeliveredAt", before);

            await using (var ctx = new UnderdomeDbContext(options))
            {
                await ctx.Database.MigrateAsync(Ct);
                Assert.Empty(await ctx.Database.GetPendingMigrationsAsync(Ct));

                var command = await ctx.Commands.AsNoTracking().SingleAsync(c => c.Id == commandId, Ct);
                Assert.Null(command.DeliveredAt);
                Assert.Equal(stationId, command.StationId);
                Assert.Equal(CommandType.RetryCleanup, command.Type);
                Assert.Equal(CommandStatus.Expired, command.Status);
                Assert.Equal(TestData.T0, command.IssuedAt);
                Assert.Equal(TestData.T0.AddSeconds(30), command.ExpiresAt);
                Assert.Equal(TestData.T0.AddSeconds(30), command.CompletedAt);
                Assert.Equal(OperatorId, command.IssuedBy);
            }

            var after = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT name FROM pragma_table_info('Commands')");
            Assert.Contains("DeliveredAt", after);
            var applied = await SqliteTestHelpers.ScalarListAsync(dbFile, "SELECT MigrationId FROM __EFMigrationsHistory");
            Assert.Contains(applied, m => m.EndsWith("_AddCommandDeliveredAt", StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    // ---------------------------------------------------------------- Supporto

    private static async Task TransitionAsync(UnderdomeServerFactory factory, Guid stationId, StationState target)
    {
        using var scope = factory.Services.CreateScope();
        var state = scope.ServiceProvider.GetRequiredService<IStationStateService>();
        await CommandValidationTests.TransitionToAsync(state, stationId, target, Ct);
    }

    private static async Task<Guid> IssueAsync(UnderdomeServerFactory factory, Guid stationId)
    {
        using var scope = factory.Services.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandService>();
        var issued = await commands.IssueAsync(stationId, CommandType.ShowMessage, new ShowMessagePayload("Ciao"), Actor.Operator(OperatorId), Ct);
        Assert.True(issued.IsIssued);
        return issued.CommandId!.Value;
    }

    private static async Task<Guid> InsertAsync(UnderdomeServerFactory factory, Guid stationId, CommandStatus status, DateTimeOffset issuedAt)
    {
        var id = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.Commands.Add(new Command
            {
                Id = id,
                StationId = stationId,
                Type = CommandType.RetryCleanup,
                PayloadJson = null,
                IssuedAt = issuedAt,
                ExpiresAt = issuedAt.AddSeconds(30),
                IssuedBy = OperatorId,
                Status = status,
                CompletedAt = status == CommandStatus.Succeeded ? issuedAt : null,
            });
            return await db.SaveChangesAsync(Ct);
        });
        return id;
    }

    private static async Task MarkDeliveredAsync(UnderdomeServerFactory factory, params Guid[] ids)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ICommandService>().MarkDeliveredAsync(ids, Ct);
    }

    private static Task<Command> CommandAsync(UnderdomeServerFactory factory, Guid id) =>
        factory.WithDbAsync(db => db.Commands.AsNoTracking().SingleAsync(c => c.Id == id, Ct));
}
