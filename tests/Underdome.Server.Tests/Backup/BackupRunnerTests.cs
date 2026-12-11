using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Underdome.Server.Backup;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Backup;

// Req: SV-03, NF-04, NF-06 - backup consistente e verificato in locale e sulla destinazione, destinazione
// assente o non valida, media incrementale senza certs, esiti nel registro e avvisi (criteri 2, 4, 5, 6, 7).
public sealed class BackupRunnerTests
{
    private const string ExpectedName = "underdome-20261210-050000.db";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- criterio 2

    [Fact]
    [Trait("Req", "SV-03")]
    [Trait("Req", "NF-04")]
    public async Task Run_WithDestination_CreatesVerifiedCopiesLocallyAndOnDestination()
    {
        await using var h = await BackupHarness.CreateAsync(events: 25);
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(ExpectedName, outcome.FileName);
        Assert.Equal(BackupDestinationStatus.Copied, outcome.Destination);
        Assert.Null(outcome.FailedPhase);

        foreach (var directory in new[] { h.LocalDirectory, h.Destination })
        {
            var file = Path.Combine(directory, ExpectedName);
            Assert.Equal([ExpectedName, ExpectedName + ".sha256"], BackupHarness.Names(directory, "underdome-*"));
            Assert.Equal(["ok"], await SqliteTestHelpers.ScalarListAsync(file, "PRAGMA integrity_check"));
            Assert.Equal(["1"], await SqliteTestHelpers.ScalarListAsync(file, "SELECT COUNT(*) FROM Sessions"));
            Assert.Equal(["25"], await SqliteTestHelpers.ScalarListAsync(file, "SELECT COUNT(*) FROM SessionEvents"));
            Assert.Equal(Sha256(file), (await File.ReadAllTextAsync(file + ".sha256", Ct)).Trim());
            Assert.Equal(new FileInfo(file).Length, outcome.SizeBytes);
        }

        Assert.Empty(h.TemporaryFiles());
    }

    [Fact]
    [Trait("Req", "NF-04")]
    public async Task Run_ReleasesItsConnections()
    {
        await using var h = await BackupHarness.CreateAsync();
        using var runner = h.CreateRunner();

        await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        // Nessun handle aperto sulla copia: si puo' spostare e cancellare subito.
        var local = Path.Combine(h.LocalDirectory, ExpectedName);
        File.Move(local, local + ".moved");
        File.Delete(local + ".moved");
        Assert.False(File.Exists(Path.Combine(h.LocalDirectory, ExpectedName + ".tmp-journal")));
    }

    // ---------------------------------------------------------------- criterio 3

    [Fact]
    [Trait("Req", "NF-04")]
    public async Task Run_WithConcurrentWrites_ProducesValidBackupAndDatabaseStaysWritable()
    {
        await using var h = await BackupHarness.CreateAsync(events: 3000);
        using var runner = h.CreateRunner();
        using var stop = new CancellationTokenSource();
        var inserted = 0;

        var writer = Task.Run(async () =>
        {
            await using var db = h.CreateContext();
            var i = 0;
            while (!stop.IsCancellationRequested)
            {
                db.SessionEvents.Add(TestData.Event(h.SessionId, h.StationId, TestData.T0.AddHours(1).AddMilliseconds(i++)));
                await db.SaveChangesAsync();
                Interlocked.Increment(ref inserted);
            }
        }, Ct);

        await TimerTimeProvider.WaitUntilAsync(() => Volatile.Read(ref inserted) >= 20, "scritture in corso");
        var outcomes = new List<BackupOutcome>();
        for (var run = 0; run < 3; run++)
        {
            h.Time.SetUtcNow(BackupHarness.At0500Rome.AddMinutes(run));
            outcomes.Add(await runner.RunAsync(BackupTrigger.Scheduled, Ct));
        }

        var duringBackups = Volatile.Read(ref inserted);
        await TimerTimeProvider.WaitUntilAsync(() => Volatile.Read(ref inserted) > duringBackups, "scritture dopo i backup");
        await stop.CancelAsync();
        await writer; // nessuna eccezione di blocco (SQLITE_BUSY) nello scrittore

        Assert.All(outcomes, o => Assert.True(o.Succeeded, o.FailedPhase));
        foreach (var outcome in outcomes)
        {
            var file = Path.Combine(h.Destination, outcome.FileName);
            Assert.Equal(["ok"], await SqliteTestHelpers.ScalarListAsync(file, "PRAGMA integrity_check"));
            var count = long.Parse((await SqliteTestHelpers.ScalarListAsync(file, "SELECT COUNT(*) FROM SessionEvents"))[0], System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(count, 3000 + 20, 3000 + duringBackups + 1);
        }

        // Il database originale resta scrivibile.
        await using (var db = h.CreateContext())
        {
            db.SessionEvents.Add(TestData.Event(h.SessionId, h.StationId, TestData.T0.AddDays(1)));
            await db.SaveChangesAsync(Ct);
        }
    }

    // ---------------------------------------------------------------- criterio 4

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_DestinationFolderMissing_LocalCopyAndDestinationMissingAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        Directory.Delete(h.Destination);
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(BackupDestinationStatus.NotFound, outcome.Destination);
        AssertLocalCopy(h);
        Assert.Empty(h.AllUsbFiles()); // Q34: nessun file scritto altrove
        Assert.False(Directory.Exists(h.Destination));
        Assert.Empty(h.TemporaryFiles());
        Assert.Equal([AlertType.BackupDestinationMissing], await AlertTypesAsync(h));
        var audit = Assert.Single(await AuditAsync(h));
        Assert.Equal(AuditActions.BackupSucceeded, audit.Action);
        Assert.False(Details(audit).GetProperty("copiedToDestination").GetBoolean());
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_WrongVolumeLabel_LocalCopyOnlyAndDestinationMissingAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.FileSystem.VolumeLabel = "ALTRA";
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(BackupDestinationStatus.LabelMismatch, outcome.Destination);
        AssertLocalCopy(h);
        Assert.Empty(h.AllUsbFiles());
        Assert.Empty(h.TemporaryFiles());
        Assert.Equal([AlertType.BackupDestinationMissing], await AlertTypesAsync(h));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_LabelMatchIsCaseInsensitive()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.FileSystem.VolumeLabel = "underdome-bk";
        using var runner = h.CreateRunner();

        Assert.Equal(BackupDestinationStatus.Copied, (await runner.RunAsync(BackupTrigger.Scheduled, Ct)).Destination);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_DestinationNotConfigured_LocalCopyAndDestinationMissingAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.Options.Destination = string.Empty;
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(BackupDestinationStatus.NotConfigured, outcome.Destination);
        AssertLocalCopy(h);
        Assert.Empty(h.AllUsbFiles());
        Assert.Equal([AlertType.BackupDestinationMissing], await AlertTypesAsync(h));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_InsufficientFreeSpace_LocalCopyAndBackupFailedAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.FileSystem.FreeSpace = 1024;
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.True(outcome.LocalCopyCreated);
        Assert.Equal(BackupDestinationStatus.InsufficientSpace, outcome.Destination);
        Assert.Equal("destination-space", outcome.FailedPhase);
        AssertLocalCopy(h);
        Assert.Empty(h.AllUsbFiles());
        Assert.Equal([AlertType.BackupFailed], await AlertTypesAsync(h));
        var audit = Assert.Single(await AuditAsync(h));
        Assert.Equal(AuditActions.BackupFailed, audit.Action);
        Assert.Equal("destination-space", Details(audit).GetProperty("phase").GetString());
        Assert.True(Details(audit).GetProperty("localCopyCreated").GetBoolean());
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_ErrorHalfwayThroughDestinationCopy_NoTemporaryLeftAndBackupFailedAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.FileSystem.FailCopyTo = path => path.StartsWith(h.Destination, StringComparison.OrdinalIgnoreCase);
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.Equal(BackupDestinationStatus.CopyFailed, outcome.Destination);
        Assert.Equal("destination-copy", outcome.FailedPhase);
        AssertLocalCopy(h);
        Assert.Empty(h.AllUsbFiles());
        Assert.Empty(h.TemporaryFiles());
        Assert.Equal([AlertType.BackupFailed], await AlertTypesAsync(h));
        Assert.Contains(h.Logs.GetSnapshot(), r => r.Id.Id == 1151);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_LocalPublishFails_NoTemporaryNoHashAndBackupFailedAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.FileSystem.FailMoveTo = path => path.StartsWith(h.LocalDirectory, StringComparison.OrdinalIgnoreCase);
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.LocalCopyCreated);
        Assert.Equal(BackupDestinationStatus.NotAttempted, outcome.Destination);
        Assert.Equal("publish-local", outcome.FailedPhase);
        Assert.Empty(BackupHarness.Names(h.LocalDirectory, "underdome-*"));
        Assert.Empty(h.AllUsbFiles());
        Assert.Empty(h.TemporaryFiles());
        Assert.Equal([AlertType.BackupFailed], await AlertTypesAsync(h));
        Assert.Equal(AuditActions.BackupFailed, Assert.Single(await AuditAsync(h)).Action);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_RemovesStaleTemporariesOfInterruptedBackups()
    {
        await using var h = await BackupHarness.CreateAsync();
        Directory.CreateDirectory(h.LocalDirectory);
        var stale = Path.Combine(h.LocalDirectory, "underdome-20261201-050000.db.tmp");
        var staleUsb = Path.Combine(h.Destination, "underdome-20261201-050000.db.tmp");
        var foreign = Path.Combine(h.LocalDirectory, "appunti.tmp");
        await File.WriteAllTextAsync(stale, "x", Ct);
        await File.WriteAllTextAsync(staleUsb, "x", Ct);
        await File.WriteAllTextAsync(foreign, "x", Ct);
        using var runner = h.CreateRunner();

        await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(File.Exists(stale));
        Assert.False(File.Exists(staleUsb));
        Assert.True(File.Exists(foreign));
    }

    // ---------------------------------------------------------------- criterio 5 (integrazione)

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_RotatesDestinationTo30AndLocalTo7_ForeignFilesUntouched()
    {
        await using var h = await BackupHarness.CreateAsync();
        var rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");
        string Old(int daysAgo) => BackupFileNames.Daily(TimeZoneInfo.ConvertTime(BackupHarness.At0500Rome.AddDays(-daysAgo).AddSeconds(-10), rome));
        Directory.CreateDirectory(h.LocalDirectory);
        for (var d = 1; d <= 44; d++)
        {
            await File.WriteAllTextAsync(Path.Combine(h.Destination, Old(d)), "vecchio", Ct);
            await File.WriteAllTextAsync(Path.Combine(h.Destination, Old(d) + ".sha256"), "x", Ct);
        }

        for (var d = 1; d <= 10; d++)
        {
            await File.WriteAllTextAsync(Path.Combine(h.LocalDirectory, Old(d)), "vecchio", Ct);
        }

        var foreign = new[] { "foto.db", "underdome-xx.db" };
        foreach (var name in foreign)
        {
            await File.WriteAllTextAsync(Path.Combine(h.Destination, name), "estraneo", Ct);
            await File.WriteAllTextAsync(Path.Combine(h.LocalDirectory, name), "estraneo", Ct);
        }

        // Copie pre-migration oltre i 90 giorni: si cancellano tranne l'ultima (decisione dell'utente, 2026-12-10).
        var preMigration = "pre-migration-none-20260801000000.db";
        var olderPreMigration = "pre-migration-none-20260501000000.db";
        await File.WriteAllTextAsync(Path.Combine(h.LocalDirectory, preMigration), "copia", Ct);
        await File.WriteAllTextAsync(Path.Combine(h.LocalDirectory, olderPreMigration), "copia", Ct);
        using var runner = h.CreateRunner();

        Assert.True((await runner.RunAsync(BackupTrigger.Scheduled, Ct)).Succeeded);

        var destination = BackupHarness.Names(h.Destination, "*.db");
        Assert.Equal(30, destination.Count(n => BackupFileNames.ParseDaily(n) is not null));
        Assert.Contains(ExpectedName, destination);
        Assert.DoesNotContain(Old(30), destination);
        Assert.Contains(Old(29), destination);
        Assert.False(File.Exists(Path.Combine(h.Destination, Old(30) + ".sha256")));
        Assert.All(foreign, n => Assert.Contains(n, destination));

        var local = BackupHarness.Names(h.LocalDirectory, "*.db");
        Assert.Equal(7, local.Count(n => BackupFileNames.ParseDaily(n) is not null));
        Assert.Contains(Old(6), local);
        Assert.DoesNotContain(Old(7), local);
        Assert.All(foreign, n => Assert.Contains(n, local));
        Assert.Contains(preMigration, local);
        Assert.DoesNotContain(olderPreMigration, local);
    }

    // ---------------------------------------------------------------- criterio 6

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_Media_CopiedIncrementally_CertsNeverCopied()
    {
        await using var h = await BackupHarness.CreateAsync();
        Directory.CreateDirectory(Path.Combine(h.MediaDirectory, "covers"));
        await File.WriteAllTextAsync(Path.Combine(h.MediaDirectory, "aa11.png"), "1", Ct);
        await File.WriteAllTextAsync(Path.Combine(h.MediaDirectory, "bb22.png"), "2", Ct);
        await File.WriteAllTextAsync(Path.Combine(h.MediaDirectory, "covers", "cc33.jpg"), "3", Ct);
        var certs = Path.Combine(h.DataDirectory, "certs");
        Directory.CreateDirectory(certs);
        await File.WriteAllTextAsync(Path.Combine(certs, "root.pfx.dpapi"), "segreto", Ct);
        using var runner = h.CreateRunner();

        var first = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(first.Succeeded);
        Assert.Equal(3, first.MediaFilesCopied);
        Assert.Equal("3", await File.ReadAllTextAsync(Path.Combine(h.Destination, "media", "covers", "cc33.jpg"), Ct));
        var copiedAt = File.GetLastWriteTimeUtc(Path.Combine(h.Destination, "media", "aa11.png"));

        await File.WriteAllTextAsync(Path.Combine(h.MediaDirectory, "dd44.png"), "4", Ct);
        h.Time.SetUtcNow(BackupHarness.At0500Rome.AddDays(1));
        var second = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.True(second.Succeeded);
        Assert.Equal(1, second.MediaFilesCopied);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(h.Destination, "media"), "*", SearchOption.AllDirectories).Length);
        Assert.Equal(copiedAt, File.GetLastWriteTimeUtc(Path.Combine(h.Destination, "media", "aa11.png")));
        Assert.DoesNotContain(h.AllUsbFiles(), f => f.Contains("certs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(BackupHarness.Names(h.LocalDirectory), n => n.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_MediaDirectoryPointingAtCerts_IsRefused()
    {
        await using var h = await BackupHarness.CreateAsync();
        var certs = Path.Combine(h.DataDirectory, "certs");
        Directory.CreateDirectory(certs);
        await File.WriteAllTextAsync(Path.Combine(certs, "root.pfx.dpapi"), "segreto", Ct);
        h.Options.MediaDirectory = "certs";
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.Equal("media", outcome.FailedPhase);
        Assert.Equal(0, outcome.MediaFilesCopied);
        Assert.DoesNotContain(h.AllUsbFiles(), f => f.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(Path.Combine(h.Destination, ExpectedName))); // il database sulla chiavetta c'e'
    }

    [Fact]
    [Trait("Req", "SV-03")]
    [Trait("Req", "SC-14")]
    public async Task Run_MediaDirectoryPointingAtKeys_IsRefusedAndPepperNeverCopied()
    {
        await using var h = await BackupHarness.CreateAsync();
        var keys = Path.Combine(h.DataDirectory, "keys");
        Directory.CreateDirectory(keys);
        await File.WriteAllTextAsync(Path.Combine(keys, "pin-pepper.dpapi"), "segreto", Ct);
        h.Options.MediaDirectory = "keys";
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.False(outcome.Succeeded);
        Assert.Equal("media", outcome.FailedPhase);
        Assert.Equal(0, outcome.MediaFilesCopied);
        Assert.DoesNotContain(h.AllUsbFiles(), f => f.EndsWith(".dpapi", StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(Path.Combine(h.Destination, ExpectedName)));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public async Task Run_MediaDisabledOrMissing_CopiesNoMedia()
    {
        await using var h = await BackupHarness.CreateAsync();
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.Scheduled, Ct); // media\ assente (fino a M3)

        Assert.True(outcome.Succeeded);
        Assert.Equal(0, outcome.MediaFilesCopied);
        Assert.False(Directory.Exists(Path.Combine(h.Destination, "media")));
    }

    // ---------------------------------------------------------------- criterio 7

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task Run_Success_WritesBackupSucceededAuditEntry()
    {
        await using var h = await BackupHarness.CreateAsync();
        using var runner = h.CreateRunner();

        var outcome = await runner.RunAsync(BackupTrigger.CatchUp, Ct);

        var audit = Assert.Single(await AuditAsync(h));
        Assert.Equal(AuditActions.BackupSucceeded, audit.Action);
        Assert.Equal(BackupHarness.At0500Rome, audit.OccurredAt);
        Assert.Equal(ExpectedName, audit.TargetId);
        var details = Details(audit);
        Assert.Equal(ExpectedName, details.GetProperty("fileName").GetString());
        Assert.Equal(outcome.SizeBytes, details.GetProperty("sizeBytes").GetInt64());
        Assert.True(details.GetProperty("copiedToDestination").GetBoolean());
        Assert.Equal("CatchUp", details.GetProperty("trigger").GetString());
        Assert.True(details.TryGetProperty("durationMs", out _));
        Assert.Empty(await AlertTypesAsync(h));
        Assert.Equal(BackupHarness.At0500Rome, await runner.GetLastSucceededAtAsync(Ct));
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task Run_RepeatedFailures_OneBackupFailedAlertPerDay_EveryOutcomeAudited()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.FileSystem.FreeSpace = 1024;
        using var runner = h.CreateRunner();

        await runner.RunAsync(BackupTrigger.CatchUp, Ct);
        h.Time.SetUtcNow(BackupHarness.At0500Rome.AddHours(2));
        await runner.RunAsync(BackupTrigger.Scheduled, Ct);
        Assert.Equal([AlertType.BackupFailed], await AlertTypesAsync(h));

        h.Time.SetUtcNow(BackupHarness.At0500Rome.AddDays(1));
        await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.Equal([AlertType.BackupFailed, AlertType.BackupFailed], await AlertTypesAsync(h));
        Assert.Equal(3, (await AuditAsync(h)).Count(a => a.Action == AuditActions.BackupFailed));
        Assert.Null(await runner.GetLastSucceededAtAsync(Ct));
    }

    [Fact]
    [Trait("Req", "NF-06")]
    public async Task Run_DestinationMissingTwiceSameDay_OneAlert()
    {
        await using var h = await BackupHarness.CreateAsync();
        h.Options.Destination = string.Empty;
        using var runner = h.CreateRunner();

        await runner.RunAsync(BackupTrigger.CatchUp, Ct);
        h.Time.SetUtcNow(BackupHarness.At0500Rome.AddHours(18)); // 23:00 a Roma, stesso giorno
        await runner.RunAsync(BackupTrigger.Scheduled, Ct);

        Assert.Equal([AlertType.BackupDestinationMissing], await AlertTypesAsync(h));
        Assert.Equal(2, (await AuditAsync(h)).Count(a => a.Action == AuditActions.BackupSucceeded));
    }

    // ---------------------------------------------------------------- utilita'

    private static void AssertLocalCopy(BackupHarness h)
    {
        Assert.Equal([ExpectedName, ExpectedName + ".sha256"], BackupHarness.Names(h.LocalDirectory, "underdome-*"));
        var file = Path.Combine(h.LocalDirectory, ExpectedName);
        Assert.Equal(Sha256(file), File.ReadAllText(file + ".sha256").Trim());
    }

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static async Task<List<AlertType>> AlertTypesAsync(BackupHarness h)
    {
        await using var db = h.CreateContext();
        return await db.Alerts.OrderBy(a => a.CreatedAt).Select(a => a.Type).ToListAsync(Ct);
    }

    private static async Task<List<AuditEntry>> AuditAsync(BackupHarness h)
    {
        await using var db = h.CreateContext();
        return await db.AuditEntries.OrderBy(a => a.OccurredAt).ToListAsync(Ct);
    }

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson!).RootElement;
}
