using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Test aggiunti da qa-engineer (piano 009, passo di test): completano i criteri 1, 3, 5, 6 e 8.
// Req: CV-01, NF-06 - matrice completa EF (modifica/cancellazione x 3 tabelle) e operazioni in blocco di EF
// che non passano dall'intercettore ma sono fermate dai trigger.
public sealed class QaAppendOnlyTests : IAsyncLifetime
{
    private TestDatabase _database = null!;
    private Guid _sessionEventId;
    private Guid _auditId;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = _database.CreateContext();
        var stationId = await TestData.AddStationAsync(db, 1);
        var session = TestData.OpenSession(stationId);
        db.Sessions.Add(session);
        var sessionEvent = TestData.Event(session.Id, stationId, TestData.T0, sequence: 1);
        var stateEvent = new StationStateEvent
        {
            Id = Guid.CreateVersion7(),
            StationId = stationId,
            FromState = StationState.Off,
            ToState = StationState.Booting,
            Trigger = StationTrigger.AgentStarted,
            OccurredAt = TestData.T0,
            ActorType = ActorType.Agent,
            ActorId = stationId,
        };
        var audit = new AuditEntry { Id = Guid.CreateVersion7(), OccurredAt = TestData.T0, ActorType = ActorType.System, Action = "Test" };
        db.AddRange(sessionEvent, stateEvent, audit);
        await db.SaveChangesAsync();
        (_sessionEventId, _auditId) = (sessionEvent.Id, audit.Id);
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    [Trait("Req", "CV-01")]
    public async Task EfDelete_SessionEvent_Throws()
    {
        await using var db = _database.CreateContext();
        db.SessionEvents.Remove(await db.SessionEvents.SingleAsync(e => e.Id == _sessionEventId, TestContext.Current.CancellationToken));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("append-only", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task EfUpdate_AuditEntry_Throws()
    {
        await using var db = _database.CreateContext();
        var entry = await db.AuditEntries.SingleAsync(e => e.Id == _auditId, TestContext.Current.CancellationToken);
        entry.Action = "Riscritto";

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("append-only", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task EfBulkUpdateAndDelete_AreAbortedByTriggers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = _database.CreateContext();

        var failures = new List<SqliteException>
        {
            await Assert.ThrowsAsync<SqliteException>(() => db.SessionEvents.ExecuteUpdateAsync(s => s.SetProperty(e => e.PayloadJson, "{}"), ct)),
            await Assert.ThrowsAsync<SqliteException>(() => db.SessionEvents.ExecuteDeleteAsync(ct)),
            await Assert.ThrowsAsync<SqliteException>(() => db.StationStateEvents.ExecuteUpdateAsync(s => s.SetProperty(e => e.Reason, "x"), ct)),
            await Assert.ThrowsAsync<SqliteException>(() => db.StationStateEvents.ExecuteDeleteAsync(ct)),
            await Assert.ThrowsAsync<SqliteException>(() => db.AuditEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.Action, "x"), ct)),
            await Assert.ThrowsAsync<SqliteException>(() => db.AuditEntries.ExecuteDeleteAsync(ct)),
        };

        Assert.All(failures, f => Assert.Contains("append-only", f.Message, StringComparison.Ordinal));
        Assert.Equal(1, await db.SessionEvents.CountAsync(ct));
        Assert.Equal(1, await db.StationStateEvents.CountAsync(ct));
        Assert.Equal(1, await db.AuditEntries.CountAsync(ct));
        Assert.Null(await db.SessionEvents.Select(e => e.PayloadJson).SingleAsync(ct));
    }
}

// Req: TR-04, TR-02, SV-02 - forma degli indici della migrazione (par. 5.3) e loro portata.
public sealed class QaSchemaTests
{
    [Theory]
    [InlineData("IX_Sessions_StationId_Open", "\"Status\" = 'Open'")]
    [InlineData("IX_AccessRequests_StationId_Pending", "\"Status\" = 'Pending'")]
    [InlineData("IX_SessionEvents_StationId_AgentSequence", "\"AgentSequence\" IS NOT NULL")]
    [InlineData("IX_Stations_AgentTokenHash", "\"AgentTokenHash\" IS NOT NULL")]
    [InlineData("IX_Stations_EnrollmentCodeHash", "\"EnrollmentCodeHash\" IS NOT NULL")]
    [Trait("Req", "TR-04")]
    public async Task FilteredUniqueIndexes_ExistWithFilter(string index, string filter)
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);

        var sql = Assert.Single(await SqliteTestHelpers.ScalarListAsync(
            database.FilePath, $"SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '{index}'"));

        Assert.StartsWith("CREATE UNIQUE INDEX", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE " + filter, sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IX_Stations_Number")]
    [InlineData("IX_StationProfiles_Name")]
    [InlineData("IX_StationRates_StationId_EffectiveFrom")]
    [Trait("Req", "SV-02")]
    public async Task UniqueIndexes_Exist(string index)
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);

        var sql = Assert.Single(await SqliteTestHelpers.ScalarListAsync(
            database.FilePath, $"SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '{index}'"));

        Assert.StartsWith("CREATE UNIQUE INDEX", sql, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "TR-04")]
    public async Task SameAgentSequence_OnDifferentStations_IsAccepted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        var first = await TestData.AddStationAsync(db, 1);
        var second = await TestData.AddStationAsync(db, 2);
        var s1 = TestData.OpenSession(first);
        var s2 = TestData.OpenSession(second);
        db.Sessions.AddRange(s1, s2);
        db.SessionEvents.AddRange(
            TestData.Event(s1.Id, first, TestData.T0, sequence: 7),
            TestData.Event(s2.Id, second, TestData.T0, sequence: 7));

        await db.SaveChangesAsync(ct);

        Assert.Equal(2, await db.SessionEvents.CountAsync(ct));
    }

    [Fact]
    [Trait("Req", "TR-02")]
    public async Task OpenSessions_OnDifferentStations_AreAccepted()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        var first = await TestData.AddStationAsync(db, 1);
        var second = await TestData.AddStationAsync(db, 2);
        db.Sessions.AddRange(TestData.OpenSession(first), TestData.OpenSession(second));

        await db.SaveChangesAsync(ct);

        Assert.Equal(2, await db.Sessions.CountAsync(s => s.Status == SessionStatus.Open, ct));
    }
}

// Req: SV-02, NF-04, NF-09 - avvio reale tramite HostRunner (scostamento 2) e seed tutto-o-niente.
public sealed class QaStartupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "underdome-tests", "qa-" + Guid.NewGuid().ToString("N"));

    private string DatabaseFile => Path.Combine(_root, "db", "underdome.db");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "NF-04")]
    public async Task HostRunner_FailingMigration_ReturnsExitCode3_AndKeepsBackup()
    {
        var ct = TestContext.Current.CancellationToken;

        // Database gia' migrato, poi la cronologia perde la migrazione: rieseguirla fallisce.
        // D-31: fuori da Development la cartella dei dati deve avere l'ACL ristretta (anche con TEMP su D:).
        DataDirectoryAcl.CreateRestricted(_root);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFile)!);
        var connectionString = DatabaseLocation.BuildConnectionString(DatabaseFile);
        var options = new DbContextOptionsBuilder<UnderdomeDbContext>();
        UnderdomeDbContextOptions.Configure(options, connectionString);
        await using (var db = new UnderdomeDbContext(options.Options))
        {
            await db.Database.MigrateAsync(ct);
        }

        using (var connection = new SqliteConnection(connectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        await SqliteTestHelpers.ExecuteAsync(DatabaseFile, "DELETE FROM __EFMigrationsHistory");
        var logs = new FakeLogCollector();

        var exitCode = await HostRunner.RunAsync(BuildApp(logs), ct);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Equal(3, exitCode);
        // Req: D-30 - EventId proprio (1020, Critical) e 1004 di HostRunner; niente 1002 "configurazione non valida".
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1020 && r.Level == LogLevel.Critical
            && r.Message.Contains("SV-02", StringComparison.Ordinal));
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004);
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1002);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "backups"), "pre-migration-none-*.db"));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task InvalidSeed_ThenValidSeed_AppliesAllOrNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var badSeed = Path.Combine(_root, "bad-seed.json");
        await File.WriteAllTextAsync(badSeed, """{ "profiles": [], "stations": [], "settings": {} }""", ct);

        await using (var refused = Factory(badSeed))
        {
            Assert.Throws<HostStartupFailedException>(() => refused.Services);
        }

        // Il tentativo fallito non ha lasciato dati parziali.
        Assert.Equal(["0"], await SqliteTestHelpers.ScalarListAsync(DatabaseFile, "SELECT COUNT(*) FROM Stations"));
        Assert.Equal(["0"], await SqliteTestHelpers.ScalarListAsync(DatabaseFile, "SELECT COUNT(*) FROM Settings"));
        Assert.Equal(["0"], await SqliteTestHelpers.ScalarListAsync(DatabaseFile, "SELECT COUNT(*) FROM AuditEntries"));

        await using var accepted = Factory(seedFile: null);
        await using var scope = accepted.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
        Assert.Equal(11, await context.Stations.CountAsync(ct));
        Assert.Equal(1, await context.AuditEntries.CountAsync(a => a.Action == AuditActions.SeedApplied, ct));
    }

    private UnderdomeServerFactory Factory(string? seedFile)
    {
        var settings = new Dictionary<string, string?> { ["Storage:DataDirectory"] = _root };
        if (seedFile is not null)
        {
            settings["Storage:SeedFile"] = seedFile;
        }

        return new UnderdomeServerFactory().WithSettings(settings);
    }

    private WebApplication BuildApp(FakeLogCollector logs)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = _root,
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Service:Name"] = "UnderdomeServerTest",
            ["Kestrel:Endpoints:Https:Url"] = "https://127.0.0.1:0",
            ["Storage:DataDirectory"] = _root,
            ["Storage:RestrictAcl"] = "true",
            ["Storage:DatabaseFile"] = "db\\underdome.db",
            ["Storage:SeedFile"] = "seed.json",
            ["Backup:LocalDirectory"] = "backups",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FakeLoggerProvider(logs));
        builder.Services.AddUnderdomeHosting(builder.Configuration);
        builder.Services.AddUnderdomePersistence(builder.Configuration);
        return builder.Build();
    }
}
