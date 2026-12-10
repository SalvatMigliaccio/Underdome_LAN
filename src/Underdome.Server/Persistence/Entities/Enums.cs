namespace Underdome.Server.Persistence.Entities;

// Enum di persistenza del server (piano 009, par. 5.3). Si salvano come testo: i valori si
// possono aggiungere senza migrazioni di dati; non rinominare quelli esistenti.

/// <summary>Stato di una richiesta di accesso (docs/04-progettazione-tecnica.md par. 2).</summary>
// Req: CV-03, PN-02
public enum AccessRequestStatus
{
    Pending,
    Accepted,
    Rejected,
    Expired,
    Cancelled,
}

/// <summary>Tipo di comando verso l'agente (elenco chiuso, par. 4, piu' BeginCleanup secondo D-27).</summary>
// Req: AG-03
public enum CommandType
{
    GrantAccess,
    DenyAccess,
    OpenSession,
    EndSession,
    PauseSession,
    ResumeSession,
    Lock,
    ShowMessage,
    CloseApp,
    Shutdown,
    Restart,
    EnterMaintenance,
    ExitMaintenance,
    RetryCleanup,
    BeginCleanup,
}

/// <summary>Stato di un comando (par. 2).</summary>
// Req: AG-03, NF-02
public enum CommandStatus
{
    Pending,
    Delivered,
    Succeeded,
    Failed,
    Expired,
}

/// <summary>Tipo di avviso per il pannello (par. 2 e Q03 della M2).</summary>
// Req: PN-05, SC-10, TR-06, WL-03, SV-03
public enum AlertType
{
    StationOffline,
    WakeFailed,
    CleanupFailed,
    StaffCall,
    SessionGap,
    SessionHourly,
    ClockSkew,
    EventAfterClose,
    BackupFailed,
    BackupDestinationMissing,
    CertificateExpiring,
    AgentError,
}

/// <summary>Da dove e' stata aperta una sessione.</summary>
// Req: PN-06
public enum SessionOpenedVia
{
    AccessRequest,
    Panel,
}

/// <summary>Stato di una sessione.</summary>
// Req: TR-02, PN-06
public enum SessionStatus
{
    Open,
    Closed,
}

/// <summary>Stato del pagamento di una sessione chiusa (D-19, PN-07).</summary>
public enum PaymentStatus
{
    Unpaid,
    Paid,
}

/// <summary>Chi ha creato un evento di sessione.</summary>
// Req: TR-04
public enum SessionEventSource
{
    Server,
    Agent,
}
