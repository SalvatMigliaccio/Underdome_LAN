namespace Underdome.Server.Persistence;

/// <summary>Messaggi di log della persistenza (EventId 1020-1029). Mai segreti nei parametri.</summary>
internal static partial class PersistenceLog
{
    // Req: D-30 - EventId proprio e codice di uscita 3 (non 1002 "configurazione non valida").
    [LoggerMessage(EventId = 1020, EventName = "DatabaseInitializationFailed", Level = LogLevel.Critical,
        Message = "Inizializzazione del database {DatabaseFile} fallita: il server non parte (SV-02, codice di uscita 3).")]
    public static partial void DatabaseInitializationFailed(ILogger logger, string databaseFile, Exception exception);

    [LoggerMessage(EventId = 1021, EventName = "PreMigrationBackupCreated", Level = LogLevel.Information,
        Message = "Copia del database prima delle migrazioni: {BackupFile}.")]
    public static partial void PreMigrationBackupCreated(ILogger logger, string backupFile);

    [LoggerMessage(EventId = 1022, EventName = "MigrationsApplying", Level = LogLevel.Information,
        Message = "Applicazione delle migrazioni: {Migrations}.")]
    public static partial void MigrationsApplying(ILogger logger, IEnumerable<string> migrations);

    [LoggerMessage(EventId = 1023, EventName = "SeedApplied", Level = LogLevel.Information,
        Message = "Dati iniziali applicati: {StationCount} postazioni.")]
    public static partial void SeedApplied(ILogger logger, int stationCount);

    [LoggerMessage(EventId = 1024, EventName = "DatabaseReady", Level = LogLevel.Information,
        Message = "Database pronto: {DatabaseFile} (journal {JournalMode}).")]
    public static partial void DatabaseReady(ILogger logger, string databaseFile, string journalMode);
}
