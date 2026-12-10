using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: SV-02 - la migrazione iniziale crea tutte le tabelle della M2 e il modello e' allineato (piano 009, criterio 1).
public sealed class MigrationTests
{
    public static readonly TheoryData<string> Tables =
    [
        "Settings", "StationProfiles", "Stations", "StationRates", "WakeSchedules", "StationStateEvents",
        "AccessRequests", "Commands", "Alerts", "Sessions", "SessionEvents", "AuditEntries", "__EFMigrationsHistory",
    ];

    [Theory]
    [MemberData(nameof(Tables))]
    [Trait("Req", "SV-02")]
    public async Task InitialMigration_CreatesTable(string table)
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);

        var names = await SqliteTestHelpers.ScalarListAsync(
            database.FilePath, "SELECT name FROM sqlite_master WHERE type = 'table'");

        Assert.Contains(table, names);
    }

    [Fact]
    [Trait("Req", "SV-02")]
    public async Task Model_AfterMigrations_HasNoPendingChanges()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken),
            m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "CV-01")]
    [Trait("Req", "NF-06")]
    public async Task InitialMigration_CreatesAppendOnlyTriggers()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);

        var triggers = await SqliteTestHelpers.ScalarListAsync(
            database.FilePath, "SELECT name FROM sqlite_master WHERE type = 'trigger' ORDER BY name");

        Assert.Equal(
            [
                "TR_AuditEntries_NoDelete", "TR_AuditEntries_NoUpdate",
                "TR_SessionEvents_NoDelete", "TR_SessionEvents_NoUpdate",
                "TR_StationStateEvents_NoDelete", "TR_StationStateEvents_NoUpdate",
            ],
            triggers);
    }

    [Fact]
    [Trait("Req", "SV-02")]
    public async Task Enums_AreStoredAsText()
    {
        await using var database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using (var db = database.CreateContext())
        {
            var stationId = await TestData.AddStationAsync(db, 1);
            db.Sessions.Add(TestData.OpenSession(stationId));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var values = await SqliteTestHelpers.ScalarListAsync(
            database.FilePath, "SELECT Status || '/' || PaymentStatus || '/' || OpenedVia FROM Sessions");
        Assert.Equal(["Open/Unpaid/Panel"], values);
        Assert.Equal(["Off"], await SqliteTestHelpers.ScalarListAsync(database.FilePath, "SELECT CurrentState FROM Stations"));
    }
}

/// <summary>Accesso SQL diretto ai file di test, senza pool (nessuna connessione resta aperta).</summary>
internal static class SqliteTestHelpers
{
    public static SqliteConnection Open(string file)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    public static async Task<List<string>> ScalarListAsync(string file, string sql)
    {
        await using var connection = Open(file);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync())
        {
            result.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return result;
    }

    public static async Task ExecuteAsync(string file, string sql)
    {
        await using var connection = Open(file);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
