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

/// <summary>Sezione <c>Backup</c>: per ora solo la cartella locale, usata dalla copia prima delle
/// migrazioni; il piano 015 aggiunge il resto.</summary>
// Req: SV-03, NF-09
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>Cartella delle copie locali, relativa a <c>Storage:DataDirectory</c> (o assoluta).</summary>
    [Required(AllowEmptyStrings = false)]
    public string LocalDirectory { get; set; } = string.Empty;
}
