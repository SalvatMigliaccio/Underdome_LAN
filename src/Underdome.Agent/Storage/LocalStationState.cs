using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;

namespace Underdome.Agent.Storage;

/// <summary>Stato della richiesta di accesso visto dall'agente (tabella <c>LocalState</c>). Valori salvati nel journal e
/// allineati per nome a <c>Underdome.Contracts.Shell.AccessRequestStatus</c> (piano 038, CV-03): aggiungere solo in fondo.</summary>
// Req: CV-03, D-08
internal enum LocalAccessRequestStatus
{
    None = 0,
    Pending = 1,
    Rejected = 2,
    Expired = 3,
    Cancelled = 4,
    Accepted = 5,
}

/// <summary>Eventi di sessione solo locali (tabella <c>LocalSessionEvents</c>, colonna <c>Type</c>): non vanno al server
/// (pausa e ripresa le decide il gestore) ma servono alla stima offline (TR-05, piano 038). I valori partono da 100 per
/// non confondersi con <see cref="AgentEventType"/>, salvato nella stessa colonna.</summary>
// Req: TR-05
internal enum LocalSessionEventKind
{
    Paused = 100,
    Resumed = 101,
}

/// <summary>Riga di <c>LocalSessionEvents</c>: <paramref name="Type"/> e' un <see cref="AgentEventType"/> oppure un
/// <see cref="LocalSessionEventKind"/>.</summary>
internal sealed record LocalSessionEventRecord(Guid EventId, Guid SessionId, int Type, DateTimeOffset OccurredAt);

/// <summary>
/// Stato locale della postazione e della sessione salvato nel journal (piano 036, par. 5.3, tabella <c>LocalState</c>).
/// Solo orari di eventi, mai contatori di tempo (TR-04).
/// </summary>
// Req: TR-04, AG-02, CV-02
internal sealed record LocalStationState(
    StationState State,
    Guid? OpenSessionId,
    DateTimeOffset? SessionOpenedAt,
    DateTimeOffset? TimeStartedAt,
    bool IsPaused,
    bool CleanupPending,
    bool MaintenanceRequested,
    LocalAccessRequestStatus AccessRequestStatus,
    DateTimeOffset UpdatedAt)
{
    /// <summary>Stato iniziale: postazione spenta, nessuna sessione.</summary>
    public static LocalStationState Initial(DateTimeOffset now) =>
        new(StationState.Off, null, null, null, false, false, false, LocalAccessRequestStatus.None, now);
}

/// <summary>Sequenze del journal (per <c>status</c> e per <c>Hello</c>).</summary>
internal sealed record JournalSequences(long NextSequence, long LastAckedSequence, int PendingEvents);

/// <summary>Esito ricordato di un comando eseguito (idempotenza, docs/04 par. 4).</summary>
internal sealed record CommandOutcomeRecord(Guid CommandId, CommandType Type, CommandOutcome Outcome, string? ErrorCode, DateTimeOffset ExecutedAt);

/// <summary>Informazioni di avvio lette dal journal (piano 037, par. 5.6).</summary>
internal sealed record JournalBootInfo(bool CleanShutdown, DateTimeOffset? LastAliveAt, DateTimeOffset? BootedAt);
