using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Server.Backup;
using Underdome.Server.Hosting;
using Underdome.Server.Panel.Auth;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;
using Underdome.Server.Time;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Backup;

/// <summary>
/// Ambiente dei test del backup: cartella dati temporanea con database migrato (WAL), "chiavetta" simulata da
/// una seconda cartella temporanea con etichetta e spazio finti (<see cref="FakeFileSystem"/>), orologio a mano.
/// Mai unita' esterne reali, mai <c>%ProgramData%</c>.
/// </summary>
internal sealed class BackupHarness : IAsyncDisposable
{
    // 10/12/2026 05:00:00 a Roma (UTC+1).
    public static readonly DateTimeOffset At0500Rome = new(2026, 12, 10, 4, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _data = new("backup-data");
    private readonly TempDirectory _usb = new("backup-usb");
    private ServiceProvider? _services;

    private BackupHarness()
    {
        Destination = _usb.Combine("UnderdomeBackup");
        Directory.CreateDirectory(Destination);
        Options = new BackupOptions
        {
            LocalDirectory = "backups",
            DailyAtLocalTime = "05:00",
            Destination = Destination,
            ExpectedVolumeLabel = "UNDERDOME-BK",
            RetentionDays = 30,
            LocalRetentionDays = 7,
            PreMigrationRetentionDays = 90,
            CatchUpAfterHours = 24,
            StartupDelaySeconds = 120,
            IncludeMedia = true,
            MediaDirectory = "media",
        };

        var paths = new DataPaths(
            Microsoft.Extensions.Options.Options.Create(new StorageOptions { DataDirectory = _data.Path, RestrictAcl = false }),
            TestHostEnvironment.Development,
            new FakeLogger<DataPaths>());
        Paths = paths;
        Location = new DatabaseLocation(
            paths,
            Microsoft.Extensions.Options.Options.Create(new DatabaseOptions { DatabaseFile = "db\\underdome.db", SeedFile = "seed.json" }),
            Microsoft.Extensions.Options.Options.Create(Options));
    }

    public BackupOptions Options { get; }

    public DataPaths Paths { get; }

    public DatabaseLocation Location { get; }

    public string DataDirectory => _data.Path;

    /// <summary>Cartella "\UnderdomeBackup" sulla chiavetta simulata.</summary>
    public string Destination { get; }

    public string LocalDirectory => Location.BackupDirectory;

    public string MediaDirectory => _data.Combine("media");

    public ManualTimeProvider Time { get; } = new(At0500Rome);

    public FakeFileSystem FileSystem { get; } = new();

    public FakeLogCollector Logs { get; } = new();

    public Guid StationId { get; private set; }

    public Guid SessionId { get; private set; }

    public static async Task<BackupHarness> CreateAsync(int events = 10)
    {
        var harness = new BackupHarness();
        Directory.CreateDirectory(Path.GetDirectoryName(harness.Location.DatabaseFile)!);
        await using (var db = harness.CreateContext())
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL");
            harness.StationId = await TestData.AddStationAsync(db, 1);
            var session = TestData.OpenSession(harness.StationId);
            harness.SessionId = session.Id;
            db.Sessions.Add(session);
            for (var i = 0; i < events; i++)
            {
                db.SessionEvents.Add(TestData.Event(session.Id, harness.StationId, TestData.T0.AddSeconds(i)));
            }

            await db.SaveChangesAsync();
        }

        return harness;
    }

    public UnderdomeDbContext CreateContext()
    {
        var builder = new DbContextOptionsBuilder<UnderdomeDbContext>();
        UnderdomeDbContextOptions.Configure(builder, Location.ConnectionString);
        return new UnderdomeDbContext(builder.Options);
    }

    public BackupRunner CreateRunner()
    {
        _services ??= BuildServices();
        return new BackupRunner(
            Location,
            Paths,
            Microsoft.Extensions.Options.Options.Create(Options),
            Microsoft.Extensions.Options.Options.Create(new TlsOptions()),
            new ServerTimeZone(Microsoft.Extensions.Options.Options.Create(new ServerOptions { TimeZone = "Europe/Rome" })),
            Time,
            FileSystem,
            _services.GetRequiredService<IServiceScopeFactory>(),
            new FakeLogger<BackupRunner>(Logs),
            Microsoft.Extensions.Options.Options.Create(new PanelAuthOptions { KeysDirectory = "keys" }));
    }

    public static IReadOnlyList<string> Names(string directory, string pattern = "*")
        => Directory.Exists(directory)
            ? Directory.GetFiles(directory, pattern).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>Tutti i file sotto le cartelle temporanee (dati e chiavetta) con estensione o suffisso ".tmp".</summary>
    public IReadOnlyList<string> TemporaryFiles()
        => Directory.GetFiles(_data.Path, "*", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(_usb.Path, "*", SearchOption.AllDirectories))
            .Where(f => Path.GetFileName(f).Contains(".tmp", StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Tutti i file della chiavetta simulata, anche fuori da "\UnderdomeBackup".</summary>
    public IReadOnlyList<string> AllUsbFiles() => Directory.GetFiles(_usb.Path, "*", SearchOption.AllDirectories);

    private ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Time);
        services.AddDbContext<UnderdomeDbContext>(o => UnderdomeDbContextOptions.Configure(o, Location.ConnectionString));
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IAlertWriter, AlertWriter>();
        return services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        using (var connection = new SqliteConnection(Location.ConnectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _data.Dispose();
        _usb.Dispose();
    }
}

/// <summary>File system vero sulle cartelle temporanee, con etichetta del volume, spazio libero ed errori finti.</summary>
internal sealed class FakeFileSystem : IFileSystem
{
    private readonly PhysicalFileSystem _inner = new();

    public string? VolumeLabel { get; set; } = "UNDERDOME-BK";

    public long? FreeSpace { get; set; } = 64L * 1024 * 1024 * 1024;

    /// <summary>Se vero per la destinazione, la copia scrive meta' file e poi fallisce (chiavetta tolta).</summary>
    public Func<string, bool> FailCopyTo { get; set; } = _ => false;

    /// <summary>Se vero per la destinazione, la rinomina fallisce.</summary>
    public Func<string, bool> FailMoveTo { get; set; } = _ => false;

    public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

    public void CreateDirectory(string path) => _inner.CreateDirectory(path);

    public bool FileExists(string path) => _inner.FileExists(path);

    public long GetFileLength(string path) => _inner.GetFileLength(path);

    public IReadOnlyList<string> GetFiles(string directory, bool recursive) => _inner.GetFiles(directory, recursive);

    public string? GetVolumeLabel(string path) => VolumeLabel;

    public long? GetAvailableFreeSpace(string path) => FreeSpace;

    public Stream OpenRead(string path) => _inner.OpenRead(path);

    public async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        if (FailCopyTo(destination))
        {
            var bytes = await File.ReadAllBytesAsync(source, cancellationToken);
            await File.WriteAllBytesAsync(destination, bytes.AsMemory(0, bytes.Length / 2).ToArray(), cancellationToken);
            throw new IOException("Simulato: dispositivo rimosso durante la copia.");
        }

        await _inner.CopyFileAsync(source, destination, cancellationToken);
    }

    public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken)
        => _inner.WriteAllTextAsync(path, contents, cancellationToken);

    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken)
        => _inner.ReadAllTextAsync(path, cancellationToken);

    public void MoveFile(string source, string destination)
    {
        if (FailMoveTo(destination))
        {
            throw new IOException("Simulato: rinomina fallita.");
        }

        _inner.MoveFile(source, destination);
    }

    public void DeleteFile(string path) => _inner.DeleteFile(path);
}
