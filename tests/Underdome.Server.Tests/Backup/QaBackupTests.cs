using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Server.Backup;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Time;
using Underdome.Server.Tls;

namespace Underdome.Server.Tests.Backup;

// Test aggiunti da qa-engineer (piano 015): corruzione durante verifica sulla destinazione, IncludeMedia=false,
// MediaDirectory padre di certs\, mutua esclusione su esecuzioni concorrenti e soglia esatta pre-migration (90 giorni, minimo 1).
public sealed class QaBackupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SV-03")]
    [Trait("Req", "NF-04")]
    public async Task Run_CorruptedDestinationCopy_FailsVerifyDeletesTmpKeepsLocal()
    {
        await using var h = await BackupHarness.CreateAsync();
        var corruptingFs = new CorruptingDestinationFileSystem(h.FileSystem, h.Destination);
        using var runner = CreateRunnerWithFs(h, corruptingFs);

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.True(outcome.LocalCopyCreated);
        Assert.Equal(BackupDestinationStatus.CopyFailed, outcome.Destination);
        Assert.Equal("destination-verify", outcome.FailedPhase);
        Assert.Single(BackupHarness.Names(h.LocalDirectory, "underdome-*.db"));
        Assert.Empty(h.AllUsbFiles());
        Assert.Empty(h.TemporaryFiles());

        await using var db = h.CreateContext();
        Assert.Equal([AlertType.BackupFailed], await db.Alerts.Select(a => a.Type).ToListAsync(Ct));
        var audit = Assert.Single(await db.AuditEntries.ToListAsync(Ct));
        Assert.Equal(AuditActions.BackupFailed, audit.Action);
        Assert.Contains("destination-verify", audit.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    [Trait("Req", "NF-09")]
    public async Task Run_IncludeMediaFalse_SkipsMediaEvenWhenPresent()
    {
        await using var h = await BackupHarness.CreateAsync();
        Directory.CreateDirectory(h.MediaDirectory);
        await File.WriteAllTextAsync(Path.Combine(h.MediaDirectory, "cover.png"), "img", Ct);
        h.Options.IncludeMedia = false;
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(0, outcome.MediaFilesCopied);
        Assert.False(Directory.Exists(Path.Combine(h.Destination, "media")));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_MediaDirectoryContainingCerts_IsRefusedAndNeverCopiesDpapi()
    {
        await using var h = await BackupHarness.CreateAsync();
        var certs = Path.Combine(h.DataDirectory, "certs");
        Directory.CreateDirectory(certs);
        await File.WriteAllTextAsync(Path.Combine(certs, "root.pfx.dpapi"), "segreto", Ct);
        h.Options.MediaDirectory = "."; // contiene certs\
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.Equal("media", outcome.FailedPhase);
        Assert.Equal(0, outcome.MediaFilesCopied);
        Assert.DoesNotContain(h.AllUsbFiles(), f => f.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public async Task Run_ConcurrentInvocations_AreSerializedBySemaphore()
    {
        await using var h = await BackupHarness.CreateAsync();
        var blockingFs = new BlockingCopyFileSystem(h.FileSystem, h.Destination);
        using var runner = CreateRunnerWithFs(h, blockingFs);

        var firstTask = runner.RunAsync(BackupTrigger.Scheduled, Ct);
        await blockingFs.FirstCopyEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        // Avanza l'orologio di 1 secondo per il secondo backup mentre il primo e' ancora fermo in copia.
        h.Time.SetUtcNow(BackupHarness.At0500Rome.AddSeconds(1));
        var secondTask = runner.RunAsync(BackupTrigger.CatchUp, Ct);

        // Il secondo backup non deve entrare in copia finche' il primo non rilascia il semaforo.
        Assert.Equal(1, blockingFs.MaxConcurrentCopies);
        blockingFs.AllowFirstCopyToContinue.SetResult();

        var outcomes = await Task.WhenAll(firstTask, secondTask);
        Assert.All(outcomes, o => Assert.True(o.Succeeded, o.FailedPhase));
        Assert.Equal(1, blockingFs.MaxConcurrentCopies);
        Assert.Equal(2, BackupHarness.Names(h.Destination, "underdome-*.db").Count);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void PreMigration_BoundaryAt90DaysAndMinimumKeptIsOne()
    {
        Assert.Equal(1, BackupRetention.PreMigrationMinimumKept);

        var now = new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero);
        static string Name(DateTimeOffset at) => $"pre-migration-init-{at:yyyyMMddHHmmss}.db";

        var recent = Name(now.AddDays(-1));
        var exactly90 = Name(now.AddDays(-90));
        var justOver90 = Name(now.AddDays(-90).AddSeconds(-1));

        // Esattamente 90 giorni non e' < cutoff: resta; 90 giorni + 1 secondo si cancella perche' c'e' almeno 1 piu' recente.
        var deleted = BackupRetention.SelectPreMigrationForDeletion([recent, exactly90, justOver90], now, 90);
        Assert.Equal([justOver90], deleted);
    }

    private static BackupRunner CreateRunnerWithFs(BackupHarness h, IFileSystem fs)
    {
        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(h.Time)
            .AddDbContext<UnderdomeDbContext>(o => UnderdomeDbContextOptions.Configure(o, h.Location.ConnectionString))
            .AddScoped<IAuditWriter, AuditWriter>()
            .AddScoped<IAlertWriter, AlertWriter>()
            .BuildServiceProvider();

        return new BackupRunner(
            h.Location,
            h.Paths,
            Options.Create(h.Options),
            Options.Create(new TlsOptions()),
            new ServerTimeZone(Options.Create(new ServerOptions { TimeZone = "Europe/Rome" })),
            h.Time,
            fs,
            services.GetRequiredService<IServiceScopeFactory>(),
            new FakeLogger<BackupRunner>(h.Logs));
    }

    private sealed class CorruptingDestinationFileSystem(IFileSystem inner, string destinationDir) : IFileSystem
    {
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public bool FileExists(string path) => inner.FileExists(path);
        public long GetFileLength(string path) => inner.GetFileLength(path);
        public IReadOnlyList<string> GetFiles(string directory, bool recursive) => inner.GetFiles(directory, recursive);
        public string? GetVolumeLabel(string path) => inner.GetVolumeLabel(path);
        public long? GetAvailableFreeSpace(string path) => inner.GetAvailableFreeSpace(path);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken) => inner.WriteAllTextAsync(path, contents, cancellationToken);
        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken) => inner.ReadAllTextAsync(path, cancellationToken);
        public void MoveFile(string source, string destination) => inner.MoveFile(source, destination);
        public void DeleteFile(string path) => inner.DeleteFile(path);

        public async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
        {
            await inner.CopyFileAsync(source, destination, cancellationToken);
            if (destination.StartsWith(destinationDir, StringComparison.OrdinalIgnoreCase)
                && destination.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = await File.ReadAllBytesAsync(destination, cancellationToken);
                bytes[bytes.Length / 2] ^= 0xFF;
                await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
            }
        }
    }

    private sealed class BlockingCopyFileSystem(IFileSystem inner, string destinationDir) : IFileSystem
    {
        private int _active;
        private int _max;
        private int _entered;

        public TaskCompletionSource FirstCopyEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AllowFirstCopyToContinue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MaxConcurrentCopies => Volatile.Read(ref _max);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public bool FileExists(string path) => inner.FileExists(path);
        public long GetFileLength(string path) => inner.GetFileLength(path);
        public IReadOnlyList<string> GetFiles(string directory, bool recursive) => inner.GetFiles(directory, recursive);
        public string? GetVolumeLabel(string path) => inner.GetVolumeLabel(path);
        public long? GetAvailableFreeSpace(string path) => inner.GetAvailableFreeSpace(path);
        public Stream OpenRead(string path) => inner.OpenRead(path);
        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken) => inner.WriteAllTextAsync(path, contents, cancellationToken);
        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken) => inner.ReadAllTextAsync(path, cancellationToken);
        public void MoveFile(string source, string destination) => inner.MoveFile(source, destination);
        public void DeleteFile(string path) => inner.DeleteFile(path);

        public async Task CopyFileAsync(string source, string destination, CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref _active);
            int observed;
            while (current > (observed = Volatile.Read(ref _max)))
            {
                Interlocked.CompareExchange(ref _max, current, observed);
            }

            try
            {
                if (destination.StartsWith(destinationDir, StringComparison.OrdinalIgnoreCase)
                    && destination.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                    && Interlocked.Increment(ref _entered) == 1)
                {
                    FirstCopyEntered.TrySetResult();
                    await AllowFirstCopyToContinue.Task.WaitAsync(cancellationToken);
                }

                await inner.CopyFileAsync(source, destination, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
