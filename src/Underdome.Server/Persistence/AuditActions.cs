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

    /// <summary>Richiesta di accesso creata dalla postazione (piano 012, CV-03).</summary>
    public const string AccessRequestCreated = "AccessRequestCreated";

    /// <summary>Richiesta di accesso annullata dalla postazione (piano 012, CV-03).</summary>
    public const string AccessRequestCancelled = "AccessRequestCancelled";

    /// <summary>Richiesta di accesso accettata dal gestore con apertura della sessione (piano 012, D-08).</summary>
    public const string AccessRequestAccepted = "AccessRequestAccepted";

    /// <summary>Richiesta di accesso rifiutata dal gestore (piano 012, D-08).</summary>
    public const string AccessRequestRejected = "AccessRequestRejected";

    /// <summary>Richiesta di accesso scaduta per timeout (piano 012, CV-03).</summary>
    public const string AccessRequestExpired = "AccessRequestExpired";

    /// <summary>Sessione aperta dal gestore dal pannello (piano 012, TR-01, D-23).</summary>
    public const string SessionOpened = "SessionOpened";

    /// <summary>Primo gioco avviato nella sessione: inizio del tempo fatturabile (piano 012, TR-03).</summary>
    public const string SessionFirstGameStarted = "SessionFirstGameStarted";

    /// <summary>Gioco successivo avviato nella sessione (piano 012, TR-03).</summary>
    public const string SessionGameStarted = "SessionGameStarted";

    /// <summary>Gioco chiuso nella sessione (piano 012, TR-03).</summary>
    public const string SessionGameStopped = "SessionGameStopped";

    /// <summary>Avvio dichiarato dall'agente per una voce che non fa partire il tempo: launcher, app, voce nulla,
    /// sconosciuta, disabilitata o non assegnata (piano 035, TR-03, Q74). Salvato come <c>GameStarted</c>.</summary>
    public const string SessionGameStartedNotBillable = "SessionGameStartedNotBillable";

    /// <summary>Sessione messa in pausa dal gestore (piano 012, TR-05).</summary>
    public const string SessionPaused = "SessionPaused";

    /// <summary>Sessione ripresa dal gestore dopo una pausa (piano 012, TR-05).</summary>
    public const string SessionResumed = "SessionResumed";

    /// <summary>Sessione chiusa con calcolo del conto (piano 012, TR-02, TR-04).</summary>
    public const string SessionEnded = "SessionEnded";

    /// <summary>Conto chiuso (pagato o da pagare) con avvio della pulizia (piano 012, D-19, Q28).</summary>
    public const string BillSettled = "BillSettled";

    /// <summary>Sessione non pagata contrassegnata come pagata in seguito (piano 012, PN-07).</summary>
    public const string SessionMarkedPaid = "SessionMarkedPaid";

    /// <summary>Conto di una sessione chiusa ricalcolato dagli eventi con importo diverso dalla cache (piano 012, TR-04).</summary>
    public const string BillRecalculated = "BillRecalculated";

    /// <summary>Magic packet Wake-on-LAN inviato per una postazione o un MAC diretto (piano 014, WL-01).</summary>
    public const string WakeSent = "WakeSent";

    /// <summary>Postazione in <c>WakingUp</c> collegata con <c>Hello</c> entro il timeout (piano 014, WL-03).</summary>
    public const string WakeSucceeded = "WakeSucceeded";

    /// <summary>Accensione Wake-on-LAN fallita per scadenza del timeout o errore di invio (piano 014, WL-03, NF-06).</summary>
    public const string WakeFailed = "WakeFailed";

    /// <summary>Sveglia programmata eseguita dal server (piano 014, WL-02, D-21).</summary>
    public const string WakeScheduleFired = "WakeScheduleFired";

    /// <summary>Avvio della pulizia dichiarato dall'agente (piano 013, AG-04, CV-02).</summary>
    public const string CleanupStarted = "CleanupStarted";

    /// <summary>"Riprova pulizia" gia' scaduto collegato a un <c>CleanupStarted</c> arrivato con la postazione Bloccata
    /// (piano 050, par. 5.3, Q86 = A): il comando resta <c>Expired</c>, la transizione si applica comunque.</summary>
    public const string RetryCleanupReconciled = "RetryCleanupReconciled";

    /// <summary>"Riprova pulizia" emesso dal gestore saltando il controllo dei reindirizzamenti del profilo
    /// (piano 076, I-3, SC-06, SC-10): dettagli solo id della postazione, del comando e dell'ultimo avviso CleanupFailed.</summary>
    public const string RetryCleanupRedirectionCheckSkipped = "RetryCleanupRedirectionCheckSkipped";

    /// <summary>Buco temporale di sessione segnalato dall'agente (piano 013, TR-06).</summary>
    public const string SessionGapDetected = "SessionGapDetected";

    /// <summary>Nuovo operatore del pannello creato (piano 016, PN-14): mai PIN o hash.</summary>
    public const string OperatorCreated = "OperatorCreated";

    /// <summary>Dati di un operatore aggiornati (nome, ruolo, stato) (piano 016, PN-14).</summary>
    public const string OperatorUpdated = "OperatorUpdated";

    /// <summary>PIN di un operatore cambiato o reimpostato (piano 016, PN-14, SC-14): mai PIN o hash.</summary>
    public const string OperatorPinChanged = "OperatorPinChanged";

    /// <summary>Blocco per tentativi falliti azzerato da un amministratore (piano 016, SC-14).</summary>
    public const string OperatorUnlocked = "OperatorUnlocked";

    /// <summary>Accesso operatore riuscito (piano 016, PN-14, SC-14).</summary>
    public const string OperatorLoginSucceeded = "OperatorLoginSucceeded";

    /// <summary>Tentativo di accesso operatore fallito (piano 016, SC-14): mai PIN.</summary>
    public const string OperatorLoginFailed = "OperatorLoginFailed";

    /// <summary>Operatore bloccato temporaneamente per troppi PIN errati (piano 016, SC-14).</summary>
    public const string OperatorLockedOut = "OperatorLockedOut";

    /// <summary>Coppia operatore + IP bloccata dopo troppi PIN errati da quella sorgente (piano 031):
    /// IP, numero di errori e durata; mai il PIN.</summary>
    public const string OperatorSourceLockedOut = "OperatorSourceLockedOut";

    /// <summary>Disconnessione esplicita di un operatore dal pannello (piano 016, SC-14).</summary>
    public const string OperatorLogout = "OperatorLogout";

    /// <summary>Avviso preso in carico (chiuso) da un operatore dal pannello (piano 017, PN-05, NF-06).</summary>
    public const string AlertAcknowledged = "AlertAcknowledged";

    /// <summary>Rettifica manuale di una sessione con motivo obbligatorio (piano 018, PN-09, NF-06).</summary>
    public const string SessionAdjusted = "SessionAdjusted";

    /// <summary>Buco temporale di sessione risolto dal gestore (piano 018, TR-06, NF-06).</summary>
    public const string SessionGapResolved = "SessionGapResolved";

    /// <summary>Nuova voce del catalogo creata (piano 019, PN-10, NF-06).</summary>
    public const string CatalogItemCreated = "CatalogItemCreated";

    /// <summary>Voce del catalogo aggiornata (piano 019, PN-10, NF-06).</summary>
    public const string CatalogItemUpdated = "CatalogItemUpdated";

    /// <summary>Voce del catalogo disabilitata (soft-delete Q50) con rimozione assegnazioni (piano 019, PN-10, NF-06).</summary>
    public const string CatalogItemDeleted = "CatalogItemDeleted";

    /// <summary>Ordine delle voci del catalogo aggiornato (piano 019, PN-10, NF-06).</summary>
    public const string CatalogOrderUpdated = "CatalogOrderUpdated";

    /// <summary>Assegnazioni postazioni di una voce del catalogo aggiornate (piano 019, PN-10, NF-06).</summary>
    public const string CatalogAssignmentsUpdated = "CatalogAssignmentsUpdated";

    /// <summary>Immagine copertina o logo caricata nello storage media (piano 019, PN-10, FE-11, NF-06).</summary>
    public const string MediaUploaded = "MediaUploaded";

    /// <summary>Immagine importata dal server da un indirizzo https, anche se deduplicata (piano 048, D-35, NF-06):
    /// host e percorso di origine, mai query o frammento.</summary>
    public const string MediaFetchedFromUrl = "MediaFetchedFromUrl";

    /// <summary>Importazione di un'immagine da indirizzo fallita, con il codice (piano 048, D-35, NF-06).</summary>
    public const string MediaFetchFailed = "MediaFetchFailed";

    /// <summary>Nuova tariffa oraria registrata per una postazione (piano 020, PN-12, TR-01, NF-06).</summary>
    public const string StationRateUpdated = "StationRateUpdated";

    /// <summary>Profilo (e opzionalmente nome visualizzato) assegnato a una postazione (piano 020, PN-13, NF-06).</summary>
    public const string StationProfileAssigned = "StationProfileAssigned";

    /// <summary>Profilo di postazione aggiornato (piano 020, PN-13, FE-07, FE-08, NF-06).</summary>
    public const string StationProfileUpdated = "StationProfileUpdated";

    /// <summary>Impostazioni generali del server aggiornate dal pannello (piano 020, NF-09, TR-02, D-23, NF-06).</summary>
    public const string SettingsUpdated = "SettingsUpdated";

    /// <summary>Nuova sveglia programmata Wake-on-LAN creata (piano 020, WL-02, NF-06).</summary>
    public const string WakeScheduleCreated = "WakeScheduleCreated";

    /// <summary>Sveglia programmata Wake-on-LAN aggiornata (piano 020, WL-02, NF-06).</summary>
    public const string WakeScheduleUpdated = "WakeScheduleUpdated";

    /// <summary>Sveglia programmata Wake-on-LAN eliminata (piano 020, WL-02, NF-06).</summary>
    public const string WakeScheduleDeleted = "WakeScheduleDeleted";
}
