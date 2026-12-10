using Underdome.Server.Time;

namespace Underdome.Server.Backup;

/// <summary>
/// Rotazione dei backup (piano 015, par. 5.4), pura sull'elenco dei nomi di una cartella:
/// un file si cancella se e' piu' vecchio di <c>retentionDays</c> (data ricavata dal nome) <b>e</b> restano
/// almeno <c>minimumKept</c> backup piu' recenti. Con la chiavetta assente per giorni lo storico non si
/// perde; i nomi che non rispettano lo schema non si toccano mai.
/// </summary>
// Req: SV-03
public static class BackupRetention
{
    /// <summary>Backup giornalieri (<c>underdome-*.db</c>, ora della sala nel nome) da cancellare.
    /// Il chiamante cancella anche il <c>.sha256</c> di ciascuno.</summary>
    public static IReadOnlyList<string> SelectDailyForDeletion(
        IEnumerable<string> fileNames,
        DateTimeOffset nowUtc,
        int retentionDays,
        int minimumKept,
        TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return Select(
            fileNames,
            name => BackupFileNames.ParseDaily(name) is { } local ? ServerTimeZone.ToUtc(local, zone) : null,
            nowUtc,
            retentionDays,
            minimumKept);
    }

    /// <summary>Copie <c>pre-migration-*.db</c> del piano 009 (orario UTC nel nome) da cancellare: piu' vecchie di
    /// <c>retentionDays</c>, tenendo sempre almeno l'ultima (decisione dell'utente, 2026-12-10).</summary>
    public static IReadOnlyList<string> SelectPreMigrationForDeletion(
        IEnumerable<string> fileNames,
        DateTimeOffset nowUtc,
        int retentionDays)
        => Select(fileNames, BackupFileNames.ParsePreMigration, nowUtc, retentionDays, PreMigrationMinimumKept);

    /// <summary>Copie <c>pre-migration-*</c> tenute comunque: l'ultima, per poter tornare indietro dall'ultima migrazione.</summary>
    public const int PreMigrationMinimumKept = 1;

    private static List<string> Select(
        IEnumerable<string> fileNames,
        Func<string, DateTimeOffset?> parse,
        DateTimeOffset nowUtc,
        int retentionDays,
        int minimumKept)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retentionDays);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumKept);

        var cutoff = nowUtc - TimeSpan.FromDays(retentionDays);
        return fileNames
            .Select(name => (Name: name, At: parse(name)))
            .Where(f => f.At is not null)
            .OrderByDescending(f => f.At)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(minimumKept) // i piu' recenti restano sempre
            .Where(f => f.At < cutoff)
            .Select(f => f.Name)
            .ToList();
    }
}
