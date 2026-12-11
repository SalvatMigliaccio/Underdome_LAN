namespace Underdome.Server.Persistence;

/// <summary>Nomi delle azioni del registro (<c>AuditEntry.Action</c>). I piani successivi ne aggiungono.</summary>
// Req: NF-06
public static class AuditActions
{
    /// <summary>Dati iniziali applicati a un database vuoto (piano 009, par. 5.6).</summary>
    public const string SeedApplied = "SeedApplied";

    /// <summary>Backup giornaliero riuscito (piano 015, par. 5.3): nome, dimensione, durata, destinazione.</summary>
    public const string BackupSucceeded = "BackupSucceeded";

    /// <summary>Backup fallito (piano 015, par. 5.3): fase e messaggio.</summary>
    public const string BackupFailed = "BackupFailed";

    /// <summary>Codice di registrazione generato per una postazione (piano 010): mai il codice.</summary>
    public const string EnrollmentCodeCreated = "EnrollmentCodeCreated";

    /// <summary>Postazione registrata con un codice monouso (piano 010): MAC, versione, IP; mai token o codice.</summary>
    public const string AgentEnrolled = "AgentEnrolled";

    /// <summary>Registrazione rifiutata (codice errato o scaduto), con l'IP (piano 010).</summary>
    public const string AgentEnrollFailed = "AgentEnrollFailed";

    /// <summary>Token di una postazione revocato (piano 010).</summary>
    public const string AgentTokenRevoked = "AgentTokenRevoked";

    /// <summary>Nuova connessione con lo stesso token: la precedente e' stata chiusa (piano 010, Q23).</summary>
    public const string AgentConnectionReplaced = "AgentConnectionReplaced";

    /// <summary>MAC dichiarato in Hello diverso da quello salvato (piano 010): vecchio e nuovo valore.</summary>
    public const string StationMacChanged = "StationMacChanged";

    /// <summary>Transizione di stato rifiutata dalla macchina a stati (piano 011, par. 5.1).</summary>
    public const string StateTransitionRejected = "StateTransitionRejected";

    /// <summary>Comando emesso verso una postazione (piano 011, par. 5.2).</summary>
    public const string CommandIssued = "CommandIssued";

    /// <summary>Esito finale di un comando dichiarato dall'agente (piano 011, par. 5.6).</summary>
    public const string CommandCompleted = "CommandCompleted";

    /// <summary>Comando scaduto prima del completamento (piano 011, par. 5.2).</summary>
    public const string CommandExpired = "CommandExpired";

    /// <summary>Esito di comando dichiarato per un comando inesistente o di un'altra postazione (piano 011, SC-13).</summary>
    public const string CommandResultForeign = "CommandResultForeign";
}
