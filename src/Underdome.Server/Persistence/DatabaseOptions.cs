using System.ComponentModel.DataAnnotations;

namespace Underdome.Server.Persistence;

/// <summary>Chiavi del database nella sezione <c>Storage</c> (piano 009, par. 5.2). Stessa sezione di
/// <c>StorageOptions</c> (piano 007), classe separata per non toccare l'hosting.</summary>
// Req: NF-09 - percorsi solo da configurazione.
public sealed class DatabaseOptions
{
    public const string SectionName = "Storage";

    /// <summary>File del database, relativo a <c>Storage:DataDirectory</c> (o assoluto).</summary>
    [Required(AllowEmptyStrings = false)]
    public string DatabaseFile { get; set; } = string.Empty;

    /// <summary>File dei dati iniziali, relativo alla cartella dell'eseguibile (o assoluto).</summary>
    [Required(AllowEmptyStrings = false)]
    public string SeedFile { get; set; } = string.Empty;
}

/// <summary>Sezione <c>Backup</c>: cartella locale (piano 009, usata anche dalla copia prima delle
/// migrazioni) e backup giornaliero (piano 015, par. 5.1). Nessun valore predefinito nel codice:
/// i valori stanno in <c>appsettings.json</c> e li controlla <c>BackupOptionsValidator</c> (NF-09).</summary>
// Req: SV-03, NF-09
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>Cartella delle copie locali, relativa a <c>Storage:DataDirectory</c> (o assoluta).</summary>
    [Required(AllowEmptyStrings = false)]
    public string LocalDirectory { get; set; } = string.Empty;

    /// <summary>Ora del backup giornaliero, <c>HH:mm</c> nel fuso di <c>Server:TimeZone</c> (Q33).</summary>
    public string DailyAtLocalTime { get; set; } = string.Empty;

    /// <summary>Cartella esterna (chiavetta), percorso assoluto; vuota = solo copia locale e avviso (Q34).</summary>
    public string Destination { get; set; } = string.Empty;

    /// <summary>Se valorizzata, la destinazione vale solo se il volume ha questa etichetta (Q34).</summary>
    public string ExpectedVolumeLabel { get; set; } = string.Empty;

    /// <summary>Giorni di storico sulla destinazione esterna; minimo 30 (SV-03).</summary>
    public int RetentionDays { get; set; }

    /// <summary>Giorni di storico della copia locale.</summary>
    public int LocalRetentionDays { get; set; }

    /// <summary>Giorni di conservazione delle copie <c>pre-migration-*</c> (piano 009).</summary>
    public int PreMigrationRetentionDays { get; set; }

    /// <summary>All'avvio, se l'ultimo backup riuscito e' piu' vecchio di queste ore, se ne fa uno.</summary>
    public int CatchUpAfterHours { get; set; }

    /// <summary>Attesa prima del backup di recupero all'avvio.</summary>
    public int StartupDelaySeconds { get; set; }

    /// <summary>Se vero, la cartella dei media si copia (in modo incrementale) sulla destinazione.</summary>
    public bool IncludeMedia { get; set; }

    /// <summary>Cartella dei media da copiare, relativa a <c>Storage:DataDirectory</c> (o assoluta).</summary>
    public string MediaDirectory { get; set; } = string.Empty;
}
