using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Persistence;

namespace Underdome.Server.Tests.Support;

/// <summary>
/// Database SQLite su file temporaneo con le migrazioni applicate, per i test dei servizi senza host
/// (piano 009, par. 5.9). Niente provider in memoria di EF: non rispetta vincoli e trigger.
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private TestDatabase(string directory)
    {
        Directory = directory;
        FilePath = Path.Combine(directory, "underdome.db");
        ConnectionString = DatabaseLocation.BuildConnectionString(FilePath);
    }

    public string Directory { get; }

    public string FilePath { get; }

    public string ConnectionString { get; }

    public static async Task<TestDatabase> CreateAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.Combine(Path.GetTempPath(), "underdome-tests", "db-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        var database = new TestDatabase(directory);
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync(cancellationToken);
        return database;
    }

    /// <summary>Un contesto nuovo (senza entita' tracciate) sullo stesso file.</summary>
    public UnderdomeDbContext CreateContext()
    {
        var builder = new DbContextOptionsBuilder<UnderdomeDbContext>();
        UnderdomeDbContextOptions.Configure(builder, ConnectionString);
        return new UnderdomeDbContext(builder.Options);
    }

    public ValueTask DisposeAsync()
    {
        using (var connection = new SqliteConnection(ConnectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        if (System.IO.Directory.Exists(Directory))
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }

        return ValueTask.CompletedTask;
    }
}
