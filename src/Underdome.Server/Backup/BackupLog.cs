namespace Underdome.Server.Backup;

/// <summary>Messaggi di log del backup (EventId 1150-1159). Solo nomi di file e cartelle: mai segreti.</summary>
internal static partial class BackupLog
{
    [LoggerMessage(EventId = 1150, EventName = "BackupSucceeded", Level = LogLevel.Information,
        Message = "Backup {FileName} riuscito ({SizeBytes} byte, {DurationMs} ms, destinazione {Destination}, {MediaFilesCopied} media copiati) (SV-03).")]
    public static partial void BackupSucceeded(ILogger logger, string fileName, long sizeBytes, long durationMs, BackupDestinationStatus destination, int mediaFilesCopied);

    [LoggerMessage(EventId = 1151, EventName = "BackupFailed", Level = LogLevel.Error,
        Message = "Backup {FileName} fallito nella fase {Phase} (copia locale presente: {LocalCopyCreated}) (SV-03).")]
    public static partial void BackupFailed(ILogger logger, string fileName, string phase, bool localCopyCreated, Exception exception);

    [LoggerMessage(EventId = 1152, EventName = "BackupDestinationUnavailable", Level = LogLevel.Warning,
        Message = "Destinazione del backup non disponibile ({Status}): solo copia locale (SV-03, Q34).")]
    public static partial void DestinationUnavailable(ILogger logger, BackupDestinationStatus status);

    [LoggerMessage(EventId = 1153, EventName = "BackupCatchUpScheduled", Level = LogLevel.Information,
        Message = "Ultimo backup riuscito: {LastSucceededAt}. Backup di recupero tra {DelaySeconds} s (SV-03).")]
    public static partial void CatchUpScheduled(ILogger logger, DateTimeOffset? lastSucceededAt, int delaySeconds);

    [LoggerMessage(EventId = 1154, EventName = "BackupNextScheduled", Level = LogLevel.Information,
        Message = "Prossimo backup: {NextLocal} (ora della sala).")]
    public static partial void NextScheduled(ILogger logger, DateTimeOffset nextLocal);

    [LoggerMessage(EventId = 1155, EventName = "BackupRotated", Level = LogLevel.Information,
        Message = "Rotazione: cancellato il backup {FileName} da {Directory}.")]
    public static partial void Rotated(ILogger logger, string fileName, string directory);

    [LoggerMessage(EventId = 1156, EventName = "BackupRotationFailed", Level = LogLevel.Warning,
        Message = "Rotazione: impossibile cancellare {FileName} da {Directory}.")]
    public static partial void RotationFailed(ILogger logger, string fileName, string directory, Exception exception);

    [LoggerMessage(EventId = 1157, EventName = "BackupReportFailed", Level = LogLevel.Error,
        Message = "Esito del backup {FileName} non registrato nel database (NF-06).")]
    public static partial void ReportFailed(ILogger logger, string fileName, Exception exception);

    [LoggerMessage(EventId = 1158, EventName = "BackupSchedulerFailed", Level = LogLevel.Error,
        Message = "Errore della pianificazione del backup.")]
    public static partial void SchedulerFailed(ILogger logger, Exception exception);
}
