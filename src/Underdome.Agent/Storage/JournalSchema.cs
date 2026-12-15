namespace Underdome.Agent.Storage;

/// <summary>
/// Schema versionato del journal (piano 036, par. 5.3). Gli script si applicano in ordine; la versione corrente sta in
/// <c>Meta('SchemaVersion')</c>. Non modificare uno script gia' rilasciato: aggiungerne uno nuovo in fondo.
/// </summary>
// Req: TR-04, NF-04
internal static class JournalSchema
{
    public static IReadOnlyList<string> Migrations { get; } =
    [
        // v1
        """
        CREATE TABLE IF NOT EXISTS Meta (
            Key TEXT NOT NULL PRIMARY KEY,
            Value TEXT NULL
        );
        CREATE TABLE Credentials (
            Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
            TokenProtected BLOB NOT NULL,
            IssuedAt TEXT NOT NULL
        );
        CREATE TABLE LocalState (
            Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
            State INTEGER NOT NULL,
            OpenSessionId TEXT NULL,
            SessionOpenedAt TEXT NULL,
            TimeStartedAt TEXT NULL,
            IsPaused INTEGER NOT NULL,
            CleanupPending INTEGER NOT NULL,
            MaintenanceRequested INTEGER NOT NULL,
            AccessRequestStatus INTEGER NOT NULL,
            UpdatedAt TEXT NOT NULL
        );
        CREATE TABLE Outbox (
            Sequence INTEGER NOT NULL PRIMARY KEY,
            EventId TEXT NOT NULL UNIQUE,
            Type INTEGER NOT NULL,
            OccurredAt TEXT NOT NULL,
            PayloadJson TEXT NULL,
            CreatedAt TEXT NOT NULL
        );
        CREATE TABLE ExecutedCommands (
            CommandId TEXT NOT NULL PRIMARY KEY,
            Type INTEGER NOT NULL,
            Outcome INTEGER NOT NULL,
            ErrorCode TEXT NULL,
            ExecutedAt TEXT NOT NULL
        );
        CREATE TABLE LocalSessionEvents (
            EventId TEXT NOT NULL PRIMARY KEY,
            SessionId TEXT NOT NULL,
            Type INTEGER NOT NULL,
            OccurredAt TEXT NOT NULL
        );
        CREATE INDEX IX_LocalSessionEvents_SessionId ON LocalSessionEvents (SessionId);
        """,

        // v2 (piano 039, par. 5.1 e 5.3): catalogo in cache e stato installato, per funzionare col server spento.
        """
        CREATE TABLE CatalogItems (
            Id TEXT NOT NULL PRIMARY KEY,
            Json TEXT NOT NULL,
            Row TEXT NOT NULL,
            SortOrder INTEGER NOT NULL,
            IsInstalled INTEGER NULL,
            CheckedAt TEXT NULL
        );
        """,
    ];

    public static int CurrentVersion => Migrations.Count;
}

/// <summary>Chiavi della tabella <c>Meta</c>.</summary>
internal static class JournalMetaKeys
{
    public const string SchemaVersion = "SchemaVersion";
    public const string StationId = "StationId";
    public const string StationNumber = "StationNumber";
    public const string NextSequence = "NextSequence";
    public const string LastAckedSequence = "LastAckedSequence";
    public const string LastExecutedCommandId = "LastExecutedCommandId";
    public const string CatalogVersion = "CatalogVersion";
    public const string ClockOffsetTicks = "ClockOffsetTicks";
    public const string LastAliveAt = "LastAliveAt";
    public const string CleanShutdown = "CleanShutdown";
    public const string BootedAt = "BootedAt";

    /// <summary>Ultima <c>StationConfig</c> ricevuta (JSON), per funzionare offline al riavvio (piano 037).</summary>
    public const string StationConfigJson = "StationConfigJson";

    /// <summary>Ultimo <c>SessionView</c> ricevuto (JSON), per la stima offline (piani 037, 041).</summary>
    public const string LastSessionViewJson = "LastSessionViewJson";
}
