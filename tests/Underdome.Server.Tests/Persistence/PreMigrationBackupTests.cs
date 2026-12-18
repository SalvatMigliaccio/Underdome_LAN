using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Underdome.Server.Hosting;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: SV-02, NF-04 - copia VACUUM INTO prima di migrare un database esistente; una migrazione che
// fallisce o un file corrotto impediscono l'avvio con codice 3 (criterio 8, Q19).
public sealed class PreMigrationBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "underdome-tests", "premig-" + Guid.NewGuid().ToString("N"));

    private string DatabaseFile => Path.Combine(_root, "db", "underdome.db");

    private string BackupDirectory => Path.Combine(_root, "backups");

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
    public async Task Startup_ExistingDatabaseWithPendingMigrations_CreatesBackupFirst()
    {
        // Un database esistente "vecchio": contiene dati ma nessuna migrazione applicata.
        Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFile)!);
        await SqliteTestHelpers.ExecuteAsync(DatabaseFile, "CREATE TABLE Legacy (Value TEXT); INSERT INTO Legacy VALUES ('dato di prima');");

        await using (var factory = SharedFactory())
        {
            _ = factory.Services;
        }

        var backup = Assert.Single(Directory.GetFiles(BackupDirectory, "pre-migration-*.db"));
        Assert.StartsWith("pre-migration-none-", Path.GetFileName(backup), StringComparison.Ordinal);
        Assert.Equal(["dato di prima"], await SqliteTestHelpers.ScalarListAsync(backup, "SELECT Value FROM Legacy"));
        Assert.Equal(7, (await SqliteTestHelpers.ScalarListAsync(DatabaseFile, "SELECT MigrationId FROM __EFMigrationsHistory")).Count); // piano 056: + AddCommandDeliveredAt
    }

    [Fact]
    [Trait("Req", "SV-02")]
    public async Task Startup_FailingMigration_IsRefused_AfterBackup()
    {
        // Database migrato, poi la cronologia perde la migrazione: rieseguirla fallisce ("table already exists").
        await using (var factory = SharedFactory())
        {
            _ = factory.Services;
        }

        await SqliteTestHelpers.ExecuteAsync(DatabaseFile, "DELETE FROM __EFMigrationsHistory");

        await using (var factory = SharedFactory())
        {
            var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);
            // Req: D-30 - EventId proprio del database (1020) e 1004 di HostRunner, niente 1002.
            Assert.DoesNotContain(ex.Records, r => r.Id.Id == 1002);
            var record = Assert.Single(ex.Records, r => r.Level == LogLevel.Critical);
            Assert.Equal(1020, record.Id.Id);
            Assert.Contains("SV-02", record.Message, StringComparison.Ordinal);
        }

        Assert.Single(Directory.GetFiles(BackupDirectory, "pre-migration-*.db"));
    }

    [Fact]
    [Trait("Req", "SV-02")]
    public async Task Startup_CorruptedDatabaseFile_IsRefused()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFile)!);
        var garbage = new byte[8192];
        new Random(9).NextBytes(garbage);
        await File.WriteAllBytesAsync(DatabaseFile, garbage, TestContext.Current.CancellationToken);

        await using var factory = SharedFactory();

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);
        Assert.Contains(ex.Records, r => r.Id.Id == 1020 && r.Message.Contains("SV-02", StringComparison.Ordinal));
        Assert.DoesNotContain(ex.Records, r => r.Id.Id == 1002);
    }

    [Fact]
    [Trait("Req", "SV-02")]
    public async Task HostRunner_CorruptedDatabaseFile_ReturnsExitCode3()
    {
        // D-31: fuori da Development la cartella dei dati deve avere l'ACL ristretta (anche con TEMP su D:).
        DataDirectoryAcl.CreateRestricted(_root);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFile)!);
        await File.WriteAllBytesAsync(DatabaseFile, "non e' un database SQLite, solo testo"u8.ToArray(), TestContext.Current.CancellationToken);
        var logs = new FakeLogCollector();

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
        var app = builder.Build();

        var exitCode = await HostRunner.RunAsync(app, TestContext.Current.CancellationToken);

        Assert.Equal(HostExitCodes.InvalidConfiguration, exitCode);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1020 && r.Level == LogLevel.Critical);
        Assert.Contains(logs.GetSnapshot(), r => r.Id.Id == 1004 && r.Message.Contains('3', StringComparison.Ordinal));
        Assert.DoesNotContain(logs.GetSnapshot(), r => r.Id.Id == 1002);
    }

    private UnderdomeServerFactory SharedFactory()
        => new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?> { ["Storage:DataDirectory"] = _root });
}
