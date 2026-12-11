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

// CommandType e' quello del protocollo (Underdome.Contracts.Agents.CommandType, piano 010): stessi nomi,
// salvato come testo, nessuna migrazione di dati (scostamento 6 del piano 009).

/// <summary>Stato di un comando (par. 2, piano 011).</summary>
// Req: AG-03, NF-02
public enum CommandStatus
{
    Pending,
    Delivered,
    Succeeded,
    Failed,
    Expired,
    Rejected,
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

/// <summary>Ruolo di un operatore del pannello (piano 016, PN-14).</summary>
// Req: PN-14, SC-14
public enum OperatorRole
{
    Operator,
    Admin,
}
