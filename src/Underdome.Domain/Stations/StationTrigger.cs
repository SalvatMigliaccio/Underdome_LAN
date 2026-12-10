namespace Underdome.Domain.Stations;

/// <summary>
/// Evento che fa scattare una transizione della postazione (docs/04-progettazione-tecnica.md par. 3).
/// <c>BootCompleted(...)</c> di par. 3 e' diviso in quattro trigger senza parametri.
/// </summary>
public enum StationTrigger
{
    AgentStarted,

    /// <summary>Riavvio imprevisto dell'agente da ogni stato tranne Spenta (D-26).</summary>
    AgentRestarted,

    BootCompletedNoSession,
    BootCompletedSessionOpen,
    BootCompletedInGame,
    BootCompletedMaintenance,
    AccessRequested,
    AccessRejected,
    AccessExpired,
    AccessCancelled,
    AccessAccepted,
    SessionOpened,
    FirstGameStarted,
    Paused,
    Resumed,
    SessionEnded,
    BillSettled,
    CleanupSucceeded,
    CleanupFailed,
    RetryCleanup,
    EnterMaintenance,
    MaintenanceCompleted,
    Shutdown,
}
