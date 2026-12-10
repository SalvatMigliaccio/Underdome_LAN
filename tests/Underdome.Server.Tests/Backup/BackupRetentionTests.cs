using System.Globalization;
using Underdome.Server.Backup;

namespace Underdome.Server.Tests.Backup;

// Req: SV-03 - rotazione: almeno 30 giorni di storico, cancellazione solo con almeno 30 backup piu'
// recenti, file estranei mai toccati (criterio 5, par. 5.4); copie pre-migration 90 giorni, sempre l'ultima.
public sealed class BackupRetentionTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    // 10/12/2026 05:00:10 a Roma.
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 4, 0, 10, TimeSpan.Zero);

    private static string Daily(int daysAgo)
        => BackupFileNames.Daily(TimeZoneInfo.ConvertTime(new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero).AddDays(-daysAgo), Rome));

    [Fact]
    [Trait("Req", "SV-03")]
    public void Daily_45DailyFiles_Keeps30Deletes15Oldest()
    {
        var files = Enumerable.Range(0, 45).Select(Daily).ToList();

        var deleted = BackupRetention.SelectDailyForDeletion(files, Now, 30, 30, Rome);

        Assert.Equal(15, deleted.Count);
        Assert.Equal(Enumerable.Range(30, 15).Select(Daily).Order(StringComparer.Ordinal), deleted.Order(StringComparer.Ordinal));
        Assert.Equal(30, files.Except(deleted).Count());
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void Daily_Last20DaysWithoutBackups_KeepsNewest30()
    {
        // Chiavetta assente per 20 giorni: i file vanno da 20 a 64 giorni fa.
        var files = Enumerable.Range(20, 45).Select(Daily).ToList();

        var deleted = BackupRetention.SelectDailyForDeletion(files, Now, 30, 30, Rome);

        // Restano i 30 piu' recenti (20..49 giorni fa) anche se piu' vecchi di 30 giorni.
        Assert.Equal(Enumerable.Range(50, 15).Select(Daily).Order(StringComparer.Ordinal), deleted.Order(StringComparer.Ordinal));
        Assert.Equal(Enumerable.Range(20, 30).Select(Daily).Order(StringComparer.Ordinal), files.Except(deleted).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void Daily_FewerThanMinimum_DeletesNothing()
    {
        var files = new[] { Daily(100), Daily(200), Daily(300) };

        Assert.Empty(BackupRetention.SelectDailyForDeletion(files, Now, 30, 30, Rome));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void Daily_ForeignFiles_AreNeverSelected()
    {
        var foreign = new[]
        {
            "foto.db",
            "underdome-xx.db",
            "underdome-20200101-000000.db.sha256",
            "underdome-20200101-000000.db.tmp",
            "UNDERDOME-20200101-000000.DB",
            "underdome-20200101-000000.db.bak",
            "pre-migration-none-20200101000000.db",
        };
        var files = Enumerable.Range(0, 45).Select(Daily).Concat(foreign).ToList();

        var deleted = BackupRetention.SelectDailyForDeletion(files, Now, 30, 30, Rome);

        Assert.Equal(15, deleted.Count);
        Assert.DoesNotContain(deleted, foreign.Contains);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void Daily_LocalCopy_Uses7Days()
    {
        var files = Enumerable.Range(0, 10).Select(Daily).ToList();

        var deleted = BackupRetention.SelectDailyForDeletion(files, Now, 7, 7, Rome);

        Assert.Equal(Enumerable.Range(7, 3).Select(Daily).Order(StringComparer.Ordinal), deleted.Order(StringComparer.Ordinal));
    }

    private static string PreMigration(int daysAgo) => "pre-migration-20261210103250_InitialCreate-"
        + Now.AddDays(-daysAgo).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".db";

    // Decisione dell'utente (2026-12-10): dopo 90 giorni si cancellano, tenendo sempre almeno l'ultima.
    [Fact]
    [Trait("Req", "SV-03")]
    public void PreMigration_OlderThan90Days_DeletedRecentOnesKept()
    {
        var files = new[] { PreMigration(10), PreMigration(100), PreMigration(400), "pre-migration-x.db", Daily(200) };

        Assert.Equal([PreMigration(100), PreMigration(400)], BackupRetention.SelectPreMigrationForDeletion(files, Now, 90));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void PreMigration_AllOlderThan90Days_KeepsOnlyNewest()
    {
        var files = new[] { PreMigration(400), PreMigration(100), PreMigration(200), Daily(300) };

        var deleted = BackupRetention.SelectPreMigrationForDeletion(files, Now, 90);

        Assert.Equal([PreMigration(200), PreMigration(400)], deleted);
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void PreMigration_SingleOldCopy_IsKept()
    {
        Assert.Empty(BackupRetention.SelectPreMigrationForDeletion([PreMigration(500)], Now, 90));
    }

    [Fact]
    [Trait("Req", "SV-03")]
    public void FileNames_DailyRoundTrip_UsesRomeLocalTime()
    {
        var local = TimeZoneInfo.ConvertTime(new DateTimeOffset(2026, 12, 10, 4, 0, 0, TimeSpan.Zero), Rome);

        var name = BackupFileNames.Daily(local);

        Assert.Equal("underdome-20261210-050000.db", name);
        Assert.Equal(new DateTime(2026, 12, 10, 5, 0, 0), BackupFileNames.ParseDaily(name));
        Assert.Null(BackupFileNames.ParseDaily("underdome-20261310-050000.db"));
    }
}
