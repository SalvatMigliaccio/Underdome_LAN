using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Backup;

// Req: SV-03, NF-06 - host vero (registrazione di AddUnderdomeBackup): al primo avvio, senza backup
// precedenti, parte il recupero dopo StartupDelaySeconds; destinazione su cartella temporanea.
public sealed class BackupStartupTests
{
    [Fact]
    [Trait("Req", "SV-03")]
    [Trait("Req", "NF-06")]
    public async Task Startup_NoPreviousBackup_RunsCatchUpBackupToDestination()
    {
        using var usb = new TempDirectory("backup-startup-usb");
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Backup:StartupDelaySeconds"] = "0",
            ["Backup:Destination"] = usb.Path,
            ["Backup:ExpectedVolumeLabel"] = string.Empty,
        });
        _ = factory.Services; // avvia l'host

        var local = Path.Combine(factory.DataDirectory, "backups");
        await TimerTimeProvider.WaitUntilAsync(
            () => Directory.Exists(local) && Directory.GetFiles(usb.Path, "underdome-*.db.sha256").Length == 1,
            "backup di recupero");
        await TimerTimeProvider.WaitUntilAsync(() => AuditCount(factory) == 1, "registro");

        var file = Assert.Single(Directory.GetFiles(local, "underdome-*.db"));
        Assert.Equal(["ok"], await SqliteTestHelpers.ScalarListAsync(file, "PRAGMA integrity_check"));
        Assert.Single(Directory.GetFiles(usb.Path, "underdome-*.db"));
        Assert.Empty(Directory.GetFiles(usb.Path, "*.tmp"));
        Assert.False(Directory.Exists(Path.Combine(usb.Path, "certs")));
    }

    private static int AuditCount(UnderdomeServerFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UnderdomeDbContext>();
        return db.AuditEntries.Count(a => a.Action == AuditActions.BackupSucceeded);
    }
}
