using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: SV-02, NF-04 - all'avvio su cartella vuota il database nasce dalle migrazioni, in WAL (criterio 2).
public sealed class DatabaseStartupTests
{
    [Fact]
    [Trait("Req", "SV-02")]
    [Trait("Req", "NF-04")]
    public async Task Startup_EmptyDataDirectory_CreatesDatabaseByMigrationsInWalMode()
    {
        await using var factory = new UnderdomeServerFactory();
        _ = factory.Services; // avvia l'host

        var file = Path.Combine(factory.DataDirectory, "db", "underdome.db");
        Assert.Equal(file, factory.Services.GetRequiredService<DatabaseLocation>().DatabaseFile);
        Assert.True(File.Exists(file));
        Assert.Equal(["wal"], await SqliteTestHelpers.ScalarListAsync(file, "PRAGMA journal_mode"));
        var history = await SqliteTestHelpers.ScalarListAsync(file, "SELECT MigrationId FROM __EFMigrationsHistory");
        Assert.Single(history, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));

        // Database nuovo: nessuna copia "pre-migration".
        var backups = Path.Combine(factory.DataDirectory, "backups");
        Assert.False(Directory.Exists(backups) && Directory.EnumerateFiles(backups).Any());
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public async Task ContextConnections_UseSynchronousFull()
    {
        await using var factory = new UnderdomeServerFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();

        var values = await db.Database.SqlQueryRaw<long>("PRAGMA synchronous").ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([2L], values); // 2 = FULL
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task ConnectionString_IsBuiltFromConfiguredPaths()
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Storage:DatabaseFile"] = "altro\\prova.db",
            ["Backup:LocalDirectory"] = "copie",
        });
        var location = factory.Services.GetRequiredService<DatabaseLocation>();

        Assert.Equal(Path.Combine(factory.DataDirectory, "altro", "prova.db"), location.DatabaseFile);
        Assert.Equal(Path.Combine(factory.DataDirectory, "copie"), location.BackupDirectory);
        Assert.Contains(location.DatabaseFile, location.ConnectionString, StringComparison.Ordinal);
        Assert.True(File.Exists(location.DatabaseFile));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task Startup_MissingDatabaseFileSetting_IsRefused()
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Storage:DatabaseFile"] = string.Empty,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        Assert.Contains(ex.Records, r => r.Id.Id == 1002 && r.Message.Contains("DatabaseFile", StringComparison.Ordinal));
    }
}
