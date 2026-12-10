using System.Globalization;
using System.Text.RegularExpressions;

namespace Underdome.Server.Backup;

/// <summary>Nomi dei file di backup (piano 015, par. 5.3 e 5.4). Solo i nomi che rispettano
/// esattamente questi schemi vengono creati, letti o ruotati: ogni altro file resta intatto.</summary>
// Req: SV-03
public static partial class BackupFileNames
{
    /// <summary>Estensione del file con l'impronta SHA-256 accanto al backup.</summary>
    public const string HashSuffix = ".sha256";

    /// <summary>Estensione dei file in scrittura: diventano definitivi solo con una rinomina.</summary>
    public const string TemporarySuffix = ".tmp";

    private const string DailyStampFormat = "yyyyMMdd-HHmmss";
    private const string PreMigrationStampFormat = "yyyyMMddHHmmss";

    /// <summary><c>underdome-yyyyMMdd-HHmmss.db</c> con l'ora locale della sala (leggibile da Max).</summary>
    public static string Daily(DateTimeOffset localTime)
        => "underdome-" + localTime.ToString(DailyStampFormat, CultureInfo.InvariantCulture) + ".db";

    /// <summary>Ora locale (senza fuso) scritta nel nome di un backup giornaliero; <c>null</c> se il
    /// nome non rispetta lo schema.</summary>
    public static DateTime? ParseDaily(string fileName)
    {
        var match = DailyPattern().Match(fileName ?? string.Empty);
        return match.Success
            && DateTime.TryParseExact(match.Groups["stamp"].Value, DailyStampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? local
            : null;
    }

    /// <summary>Istante UTC di una copia <c>pre-migration-&lt;migrazione&gt;-yyyyMMddHHmmss.db</c> (piano 009,
    /// orario UTC nel nome); <c>null</c> se il nome non rispetta lo schema.</summary>
    public static DateTimeOffset? ParsePreMigration(string fileName)
    {
        var match = PreMigrationPattern().Match(fileName ?? string.Empty);
        return match.Success
            && DateTime.TryParseExact(match.Groups["stamp"].Value, PreMigrationStampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)
            ? new DateTimeOffset(utc, TimeSpan.Zero)
            : null;
    }

    /// <summary>Vero per i file temporanei lasciati da un backup interrotto (<c>underdome-*.db.tmp</c>,
    /// con i file accessori di SQLite): si possono cancellare senza rischi.</summary>
    public static bool IsStaleTemporary(string fileName) => TemporaryPattern().IsMatch(fileName ?? string.Empty);

    [GeneratedRegex(@"^underdome-\d{8}-\d{6}\.db(\.sha256)?\.tmp(-journal|-wal|-shm)?$", RegexOptions.CultureInvariant)]
    private static partial Regex TemporaryPattern();

    [GeneratedRegex(@"^underdome-(?<stamp>\d{8}-\d{6})\.db$", RegexOptions.CultureInvariant)]
    private static partial Regex DailyPattern();

    [GeneratedRegex(@"^pre-migration-.+-(?<stamp>\d{14})\.db$", RegexOptions.CultureInvariant)]
    private static partial Regex PreMigrationPattern();
}
