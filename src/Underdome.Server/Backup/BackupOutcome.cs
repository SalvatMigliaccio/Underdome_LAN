namespace Underdome.Server.Backup;

/// <summary>Chi ha fatto partire un backup.</summary>
// Req: SV-03
public enum BackupTrigger
{
    /// <summary>Orario giornaliero (<c>Backup:DailyAtLocalTime</c>).</summary>
    Scheduled,

    /// <summary>Recupero all'avvio: l'ultimo backup riuscito e' piu' vecchio di <c>Backup:CatchUpAfterHours</c>.</summary>
    CatchUp,
}

/// <summary>Esito della copia sulla destinazione esterna.</summary>
// Req: SV-03
public enum BackupDestinationStatus
{
    /// <summary>La copia locale e' fallita: la destinazione non e' stata provata.</summary>
    NotAttempted,

    /// <summary><c>Backup:Destination</c> vuoto.</summary>
    NotConfigured,

    /// <summary>La cartella non esiste (chiavetta assente o lettera di unita' cambiata).</summary>
    NotFound,

    /// <summary>Il volume non ha l'etichetta <c>Backup:ExpectedVolumeLabel</c> (Q34).</summary>
    LabelMismatch,

    /// <summary>Spazio libero minore di due volte la dimensione del backup.</summary>
    InsufficientSpace,

    /// <summary>Errore durante la copia o la verifica sulla destinazione.</summary>
    CopyFailed,

    /// <summary>Backup copiato e verificato sulla destinazione.</summary>
    Copied,
}

/// <summary>Risultato di <see cref="IBackupRunner.RunAsync"/>.</summary>
/// <param name="Succeeded">Vero se non c'e' stato alcun errore (una destinazione assente non e' un errore: c'e' l'avviso).</param>
/// <param name="FileName">Nome del file di backup (<c>underdome-yyyyMMdd-HHmmss.db</c>).</param>
/// <param name="LocalCopyCreated">Vero se la copia locale verificata esiste.</param>
/// <param name="SizeBytes">Dimensione del file (0 se la copia locale e' fallita).</param>
/// <param name="Destination">Esito della copia esterna.</param>
/// <param name="FailedPhase">Fase fallita (<c>vacuum</c>, <c>verify</c>, <c>publish-local</c>, <c>destination-space</c>,
/// <c>destination-copy</c>, <c>destination-verify</c>, <c>destination-publish</c>, <c>media</c>); <c>null</c> se riuscito.</param>
/// <param name="MediaFilesCopied">File di <c>media\</c> copiati in questo backup (solo quelli nuovi).</param>
// Req: SV-03, NF-06
public sealed record BackupOutcome(
    bool Succeeded,
    string FileName,
    bool LocalCopyCreated,
    long SizeBytes,
    BackupDestinationStatus Destination,
    string? FailedPhase,
    int MediaFilesCopied);

/// <summary>Esegue un backup (piano 015, par. 5.3). Un solo backup alla volta.</summary>
// Req: SV-03, NF-04, NF-06
public interface IBackupRunner
{
    Task<BackupOutcome> RunAsync(BackupTrigger trigger, CancellationToken cancellationToken);

    /// <summary>Istante dell'ultimo <c>BackupSucceeded</c> nel registro; <c>null</c> se non ce ne sono.</summary>
    Task<DateTimeOffset?> GetLastSucceededAtAsync(CancellationToken cancellationToken);
}
