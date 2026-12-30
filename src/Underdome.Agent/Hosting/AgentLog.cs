using Microsoft.Extensions.Logging;
using Underdome.Agent.Configuration;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;

namespace Underdome.Agent.Hosting;

/// <summary>Eventi di log dell'agente con EventId stabili (piani 036, 037). Mai token, codici di registrazione o
/// altri segreti nei parametri (CLAUDE.md regola 5).</summary>
// Req: AG-01, AG-02, AG-04, SC-13, NF-09
internal static partial class AgentLog
{
    // 1000-1099: avvio e configurazione (piano 036).
    [LoggerMessage(EventId = 1001, EventName = "InvalidConfiguration", Level = LogLevel.Critical,
        Message = "Configurazione dell'agente non valida: {Failures} L'agente non parte (codice 3).")]
    public static partial void InvalidConfiguration(ILogger logger, IEnumerable<string> failures);

    [LoggerMessage(EventId = 1002, EventName = "SessionModeNotAllowed", Level = LogLevel.Critical,
        Message = "SessionMode = CurrentUser e' ammesso solo nell'ambiente Development (ambiente attuale: {Environment}). L'agente non parte (codice 3).")]
    public static partial void SessionModeNotAllowed(ILogger logger, string environment);

    [LoggerMessage(EventId = 1003, EventName = "DataDirectoryAclTooBroad", Level = LogLevel.Critical,
        Message = "La cartella dei dati {Path} e' accessibile a gruppi ampi (Users, Authenticated Users, Everyone o INTERACTIVE). L'agente non parte (codice 3).")]
    public static partial void DataDirectoryAclTooBroad(ILogger logger, string path);

    [LoggerMessage(EventId = 1004, EventName = "CaFingerprintMismatch", Level = LogLevel.Critical,
        Message = "L'impronta SHA-256 della CA {Path} non coincide con Agent:Server:CaSha256. L'agente non parte (codice 3).")]
    public static partial void CaFingerprintMismatch(ILogger logger, string path);

    [LoggerMessage(EventId = 1005, EventName = "JournalUnavailable", Level = LogLevel.Critical,
        Message = "Journal locale {Path} non apribile o non valido. L'agente non parte (codice 3).")]
    public static partial void JournalUnavailable(ILogger logger, string path, Exception exception);

    [LoggerMessage(EventId = 1006, EventName = "StartupAborted", Level = LogLevel.Error,
        Message = "Avvio dell'agente interrotto con codice di uscita {ExitCode}.")]
    public static partial void StartupAborted(ILogger logger, int exitCode);

    [LoggerMessage(EventId = 1007, EventName = "AgentCrashed", Level = LogLevel.Critical,
        Message = "Errore non gestito: l'agente si ferma (codice 1).")]
    public static partial void AgentCrashed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1008, EventName = "AgentNotEnrolled", Level = LogLevel.Warning,
        Message = "Postazione non registrata: nessun collegamento al server. Eseguire 'Underdome.Agent.exe enroll' da un prompt elevato.")]
    public static partial void AgentNotEnrolled(ILogger logger);

    [LoggerMessage(EventId = 1009, EventName = "DataDirectoryReady", Level = LogLevel.Information,
        Message = "Cartella dei dati pronta: {Path} (modalita' {Mode}).")]
    public static partial void DataDirectoryReady(ILogger logger, string path, AgentSessionMode mode);

    [LoggerMessage(EventId = 1010, EventName = "CaCertificateUnreadable", Level = LogLevel.Critical,
        Message = "CA della sala {Path} non leggibile. L'agente non parte (codice 3).")]
    public static partial void CaCertificateUnreadable(ILogger logger, string path);

    [LoggerMessage(EventId = 1011, EventName = "DevelopmentCertificateTrusted", Level = LogLevel.Warning,
        Message = "Certificato di sviluppo accettato verso {Host} (solo Development e loopback, mai sulle postazioni).")]
    public static partial void DevelopmentCertificateTrusted(ILogger logger, string host);

    [LoggerMessage(EventId = 1012, EventName = "AgentStarted", Level = LogLevel.Information,
        Message = "Agente avviato: modalita' {Mode}, ambiente {Environment}, versione {Version}.")]
    public static partial void AgentStarting(ILogger logger, AgentSessionMode mode, string environment, string version);

    [LoggerMessage(EventId = 1013, EventName = "DataDirectoryUnsafe", Level = LogLevel.Critical,
        Message = "La cartella {Path} non e' sicura ({Reason}): nessuna modifica. L'agente non parte (codice 3).")]
    public static partial void DataDirectoryUnsafe(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 1014, EventName = "CacheDirectoryUnsafe", Level = LogLevel.Error,
        Message = "La cartella della cache {Path} non e' sicura ({Reason}): nessuna modifica, immagini del catalogo non disponibili.")]
    public static partial void CacheDirectoryUnsafe(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 1015, EventName = "ClientAccountForbidden", Level = LogLevel.Critical,
        Message = "L'utente cliente {Sid} non e' ammesso ({Reason}: amministratore o in un gruppo vietato da Agent:ClientGroups:Forbidden). L'agente non parte (codice 3).")]
    public static partial void ClientAccountForbidden(ILogger logger, string sid, string reason);

    [LoggerMessage(EventId = 1016, EventName = "ClientAccountNotVerified", Level = LogLevel.Warning,
        Message = "L'utente cliente {Sid} non risulta nel gruppo Agent:ClientGroups:Required o i suoi gruppi non sono verificabili ({Reason}): ogni pulizia fallira' con client-account-rejected finche' non si applica il lockdown 072.")]
    public static partial void ClientAccountNotVerified(ILogger logger, string sid, string reason);

    // 1100-1199: registrazione (piano 036, par. 5.5).
    [LoggerMessage(EventId = 1101, EventName = "EnrollSucceeded", Level = LogLevel.Information,
        Message = "Postazione {StationNumber} registrata presso {Server} (MAC {MacAddress}).")]
    public static partial void EnrollSucceeded(ILogger logger, int stationNumber, string server, string macAddress);

    [LoggerMessage(EventId = 1102, EventName = "EnrollRejected", Level = LogLevel.Warning,
        Message = "Registrazione rifiutata dal server {Server}: HTTP {StatusCode}.")]
    public static partial void EnrollRejected(ILogger logger, string server, int statusCode);

    [LoggerMessage(EventId = 1103, EventName = "EnrollUnreachable", Level = LogLevel.Warning,
        Message = "Server {Server} non raggiungibile durante la registrazione ({ErrorType}).")]
    public static partial void EnrollUnreachable(ILogger logger, string server, string errorType);

    // 1200-1299: collegamento al server (piano 037).
    [LoggerMessage(EventId = 1201, EventName = "ServerConnected", Level = LogLevel.Information,
        Message = "Collegato al server {Server}.")]
    public static partial void ServerConnected(ILogger logger, string server);

    [LoggerMessage(EventId = 1202, EventName = "ServerDisconnected", Level = LogLevel.Warning,
        Message = "Collegamento al server perso ({ErrorType}): nuovo tentativo tra {DelaySeconds} s.")]
    public static partial void ServerDisconnected(ILogger logger, string errorType, int delaySeconds);

    [LoggerMessage(EventId = 1203, EventName = "ServerConnectFailed", Level = LogLevel.Warning,
        Message = "Collegamento al server non riuscito ({ErrorType}): nuovo tentativo tra {DelaySeconds} s.")]
    public static partial void ServerConnectFailed(ILogger logger, string errorType, int delaySeconds);

    [LoggerMessage(EventId = 1204, EventName = "TokenRejected", Level = LogLevel.Error,
        Message = "Il server ha rifiutato il token della postazione (revocato o non valido): ripetere 'enroll'. Nuovo tentativo tra {DelaySeconds} s.")]
    public static partial void TokenRejected(ILogger logger, int delaySeconds);

    [LoggerMessage(EventId = 1205, EventName = "UnsupportedProtocol", Level = LogLevel.Error,
        Message = "Il server non accetta la versione del protocollo {ProtocolVersion}: aggiornare l'agente. Nuovo tentativo tra {DelaySeconds} s.")]
    public static partial void UnsupportedProtocol(ILogger logger, int protocolVersion, int delaySeconds);

    [LoggerMessage(EventId = 1206, EventName = "HelloCompleted", Level = LogLevel.Information,
        Message = "Hello completato: postazione {StationNumber}, stato del server {ServerState}, ultima sequenza del server {ServerLastSequence}, comandi in attesa {PendingCommands}, scarto orologio {ClockOffsetMs} ms.")]
    public static partial void HelloCompleted(ILogger logger, int stationNumber, StationState serverState, long serverLastSequence, int pendingCommands, long clockOffsetMs);

    [LoggerMessage(EventId = 1207, EventName = "ServerCertificateRejected", Level = LogLevel.Error,
        Message = "Certificato del server {Host} rifiutato: non firmato dalla CA fissata o nome non corrispondente.")]
    public static partial void ServerCertificateRejected(ILogger logger, string host);

    [LoggerMessage(EventId = 1208, EventName = "ClockSkewDetected", Level = LogLevel.Warning,
        Message = "Orologio locale scostato di {OffsetSeconds} s dal server (soglia {ThresholdSeconds} s): gli eventi usano l'ora del server.")]
    public static partial void ClockSkewDetected(ILogger logger, long offsetSeconds, int thresholdSeconds);

    [LoggerMessage(EventId = 1209, EventName = "ServerSequenceBehind", Level = LogLevel.Warning,
        Message = "Il server ha confermato fino a {ServerLastSequence}, il journal fino a {LocalLastAcked}: si rimanda da {ServerLastSequence} + 1.")]
    public static partial void ServerSequenceBehind(ILogger logger, long serverLastSequence, long localLastAcked);

    // 1300-1399: coda degli eventi, heartbeat e avvisi (piano 037).
    [LoggerMessage(EventId = 1301, EventName = "EventsAcknowledged", Level = LogLevel.Debug,
        Message = "Eventi confermati fino a {LastSequence} ({Count} inviati).")]
    public static partial void EventsAcknowledged(ILogger logger, long lastSequence, int count);

    [LoggerMessage(EventId = 1302, EventName = "EventRejected", Level = LogLevel.Warning,
        Message = "Evento {Sequence} di tipo {EventType} rifiutato dal server: {Reason}.")]
    public static partial void EventRejected(ILogger logger, long sequence, AgentEventType eventType, EventRejectionReason reason);

    [LoggerMessage(EventId = 1303, EventName = "BatchTooLarge", Level = LogLevel.Warning,
        Message = "Lotto di eventi troppo grande per il server: si riduce a {BatchSize}.")]
    public static partial void BatchTooLarge(ILogger logger, int batchSize);

    [LoggerMessage(EventId = 1304, EventName = "OutboxSendFailed", Level = LogLevel.Warning,
        Message = "Invio degli eventi non riuscito ({ErrorType}): nuovo tentativo al prossimo collegamento o tra {RetrySeconds} s.")]
    public static partial void OutboxSendFailed(ILogger logger, string errorType, int retrySeconds);

    [LoggerMessage(EventId = 1305, EventName = "HeartbeatFailed", Level = LogLevel.Debug,
        Message = "Heartbeat non inviato ({ErrorType}).")]
    public static partial void HeartbeatFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 1306, EventName = "AlertDropped", Level = LogLevel.Warning,
        Message = "Coda degli avvisi offline piena ({Capacity}): scartato l'avviso piu' vecchio di tipo {AlertType}.")]
    public static partial void AlertDropped(ILogger logger, int capacity, AgentAlertType alertType);

    [LoggerMessage(EventId = 1307, EventName = "AlertSendFailed", Level = LogLevel.Warning,
        Message = "Invio dell'avviso {AlertType} non riuscito ({ErrorType}): resta in coda.")]
    public static partial void AlertSendFailed(ILogger logger, AgentAlertType alertType, string errorType);

    [LoggerMessage(EventId = 1309, EventName = "ServerMessageIgnored", Level = LogLevel.Warning,
        Message = "Messaggio {Method} del server non valido: ignorato.")]
    public static partial void ServerMessageIgnored(ILogger logger, string method);

    // 1400-1499: stato locale e sequenza di avvio (piano 037).
    [LoggerMessage(EventId = 1401, EventName = "LocalTransitionRejected", Level = LogLevel.Warning,
        Message = "Transizione locale rifiutata: {State} + {Trigger} ({Error}).")]
    public static partial void LocalTransitionRejected(ILogger logger, StationState state, StationTrigger trigger, TransitionError? error);

    [LoggerMessage(EventId = 1402, EventName = "LocalStateChanged", Level = LogLevel.Information,
        Message = "Stato locale: {From} -> {To} ({Trigger}).")]
    public static partial void LocalStateChanged(ILogger logger, StationState from, StationState to, StationTrigger trigger);

    [LoggerMessage(EventId = 1403, EventName = "ServerStateAdopted", Level = LogLevel.Information,
        Message = "Stato locale allineato al server: {From} -> {To}, sessione {SessionId}.")]
    public static partial void ServerStateAdopted(ILogger logger, StationState from, StationState to, Guid? sessionId);

    [LoggerMessage(EventId = 1404, EventName = "BootTrigger", Level = LogLevel.Information,
        Message = "Avvio dell'agente: {Trigger} (spegnimento ordinato precedente: {CleanShutdown}).")]
    public static partial void BootTrigger(ILogger logger, AgentStateTrigger trigger, bool cleanShutdown);

    [LoggerMessage(EventId = 1405, EventName = "SessionGapDetected", Level = LogLevel.Warning,
        Message = "Buco nella sessione {SessionId}: agente fermo da {From:O} a {To:O}.")]
    public static partial void SessionGapDetected(ILogger logger, Guid sessionId, DateTimeOffset from, DateTimeOffset to);

    [LoggerMessage(EventId = 1406, EventName = "BootCompleted", Level = LogLevel.Information,
        Message = "Fine avvio: {Trigger} (server raggiunto: {ServerReached}).")]
    public static partial void BootCompleted(ILogger logger, AgentStateTrigger trigger, bool serverReached);

    [LoggerMessage(EventId = 1407, EventName = "BootTriggerRetried", Level = LogLevel.Warning,
        Message = "Il server ha rifiutato {Rejected}: si riprova una volta con {Retry}.")]
    public static partial void BootTriggerRetried(ILogger logger, AgentStateTrigger rejected, AgentStateTrigger retry);

    [LoggerMessage(EventId = 1409, EventName = "CommandStateForced", Level = LogLevel.Warning,
        Message = "Stato locale allineato al server con un trigger non ammesso localmente: {From} + {Trigger} -> {To}.")]
    public static partial void CommandStateForced(ILogger logger, StationState from, StationTrigger trigger, StationState to);

    // 1500-1599: comandi del server (piano 038).
    [LoggerMessage(EventId = 1501, EventName = "CommandProcessed", Level = LogLevel.Information,
        Message = "Comando {CommandType} ({CommandId}): {Outcome} {ErrorCode}.")]
    public static partial void CommandProcessed(ILogger logger, CommandType commandType, Guid commandId, CommandOutcome outcome, string? errorCode);

    [LoggerMessage(EventId = 1502, EventName = "CommandRepeated", Level = LogLevel.Information,
        Message = "Comando {CommandType} ({CommandId}) gia' eseguito: si rimanda l'esito {Outcome} senza rieseguirlo.")]
    public static partial void CommandRepeated(ILogger logger, CommandType commandType, Guid commandId, CommandOutcome outcome);

    [LoggerMessage(EventId = 1503, EventName = "CommandFailed", Level = LogLevel.Error,
        Message = "Comando {CommandType} ({CommandId}) fallito per un errore imprevisto dell'agente (agent-error).")]
    public static partial void CommandFailed(ILogger logger, CommandType commandType, Guid commandId, Exception exception);

    [LoggerMessage(EventId = 1504, EventName = "CommandAligned", Level = LogLevel.Warning,
        Message = "Comando {CommandType} ({CommandId}) gia' applicato dal server: stato locale {From} allineato a {To}.")]
    public static partial void CommandAligned(ILogger logger, CommandType commandType, Guid commandId, StationState from, StationState to);

    [LoggerMessage(EventId = 1505, EventName = "CommandSessionAdopted", Level = LogLevel.Warning,
        Message = "Sessione del comando diversa da quella locale ({LocalSessionId}): si adotta {SessionId} del server.")]
    public static partial void CommandSessionAdopted(ILogger logger, Guid? localSessionId, Guid sessionId);

    [LoggerMessage(EventId = 1506, EventName = "CommandNotAllowedInState", Level = LogLevel.Information,
        Message = "Comando {CommandType} ({CommandId}) non ammesso nello stato {State}: not-allowed-in-state.")]
    public static partial void CommandNotAllowedInState(ILogger logger, CommandType commandType, Guid commandId, StationState state);

    [LoggerMessage(EventId = 1507, EventName = "MessageForwarded", Level = LogLevel.Information,
        Message = "Messaggio del gestore ({CommandId}, {Length} caratteri): consegnato alla shell {Delivered}.")]
    public static partial void MessageForwarded(ILogger logger, Guid commandId, int length, bool delivered);

    // 1600-1649: pulizia (piano 038).
    [LoggerMessage(EventId = 1601, EventName = "CleanupStarted", Level = LogLevel.Information,
        Message = "Pulizia avviata: {Steps} passi, consenso alla pulizia incompleta {PartialAcknowledged}.")]
    public static partial void CleanupStarted(ILogger logger, int steps, bool partialAcknowledged);

    [LoggerMessage(EventId = 1602, EventName = "CleanupStepSucceeded", Level = LogLevel.Information,
        Message = "Passo di pulizia {Step} riuscito.")]
    public static partial void CleanupStepSucceeded(ILogger logger, string step);

    [LoggerMessage(EventId = 1603, EventName = "CleanupStepFailed", Level = LogLevel.Warning,
        Message = "Passo di pulizia {Step} fallito: {ErrorCode}.")]
    public static partial void CleanupStepFailed(ILogger logger, string step, string errorCode);

    [LoggerMessage(EventId = 1604, EventName = "CleanupStepError", Level = LogLevel.Error,
        Message = "Passo di pulizia {Step}: errore imprevisto.")]
    public static partial void CleanupStepError(ILogger logger, string step, Exception exception);

    [LoggerMessage(EventId = 1605, EventName = "CleanupFailed", Level = LogLevel.Warning,
        Message = "Pulizia non riuscita ({ErrorCode}): {Description} L'avviso al gestore lo crea il server dall'evento (SC-10, Q119).")]
    public static partial void CleanupFailed(ILogger logger, string errorCode, string description);

    [LoggerMessage(EventId = 1606, EventName = "CleanupSucceeded", Level = LogLevel.Information,
        Message = "Pulizia riuscita: postazione Pronta.")]
    public static partial void CleanupSucceeded(ILogger logger);

    [LoggerMessage(EventId = 1607, EventName = "CleanupSkipped", Level = LogLevel.Information,
        Message = "Pulizia non avviata: stato locale {State} (serve Pulizia).")]
    public static partial void CleanupSkipped(ILogger logger, StationState state);

    [LoggerMessage(EventId = 1608, EventName = "PartialCleanupAcknowledged", Level = LogLevel.Warning,
        Message = "Agent:Cleanup:PartialCleanupAcknowledged = true: la pulizia porta a Pronta senza i passi di M6 (profilo, launcher). Ammesso solo sul PC di sviluppo o sul PC pilota con account di prova (Q69).")]
    public static partial void PartialCleanupAcknowledged(ILogger logger);

    [LoggerMessage(EventId = 1609, EventName = "RetryCleanupRealigned", Level = LogLevel.Warning,
        Message = "Riprova pulizia {CommandId} con stato locale {State}: per il server la postazione e' Bloccata, allineamento a Pulizia e nuova pulizia.")]
    public static partial void RetryCleanupRealigned(ILogger logger, Guid commandId, StationState state);

    // 1610-1649: passi della pulizia del piano 071 (profilo usa-e-getta, launcher). Mai percorsi, nomi di file o valori.
    [LoggerMessage(EventId = 1610, EventName = "PartialCleanupAcknowledgedIgnored", Level = LogLevel.Information,
        Message = "Agent:Cleanup:PartialCleanupAcknowledged = true ignorato: la pulizia ha tutti i passi del piano 071 ed e' completa.")]
    public static partial void PartialCleanupAcknowledgedIgnored(ILogger logger);

    [LoggerMessage(EventId = 1611, EventName = "CleanupStepSkippedDevMode", Level = LogLevel.Information,
        Message = "Passo di pulizia {Step} saltato: SessionMode = CurrentUser (sviluppo, Q70); la pulizia non conta come completa.")]
    public static partial void CleanupStepSkippedDevMode(ILogger logger, string step);

    [LoggerMessage(EventId = 1612, EventName = "CleanupClientSidRejected", Level = LogLevel.Error,
        Message = "Passo di pulizia {Step}: SID del cliente {Sid} non ammesso ({Reason}); nessuna operazione sul profilo.")]
    public static partial void CleanupClientSidRejected(ILogger logger, string step, string sid, string reason);

    [LoggerMessage(EventId = 1613, EventName = "ProfileHiveNotLoaded", Level = LogLevel.Information,
        Message = "Registro dell'utente {Sid} non caricato (nessuna sessione): controllo dei reindirizzamenti non necessario.")]
    public static partial void ProfileHiveNotLoaded(ILogger logger, string sid);

    [LoggerMessage(EventId = 1614, EventName = "ProfileRedirected", Level = LogLevel.Warning,
        Message = "Reindirizzamento fuori dal profilo del cliente: chiave {Key}, valore {ValueName} (Q118; nulla cancellato fuori dal profilo).")]
    public static partial void ProfileRedirected(ILogger logger, string key, string valueName);

    [LoggerMessage(EventId = 1615, EventName = "ClientLogoffNothingToDo", Level = LogLevel.Information,
        Message = "Nessuna sessione del cliente da disconnettere.")]
    public static partial void ClientLogoffNothingToDo(ILogger logger);

    [LoggerMessage(EventId = 1616, EventName = "ClientLogoffRequested", Level = LogLevel.Information,
        Message = "Logout della sessione {SessionId} del cliente (stato {State}): Win32 {Win32Error}.")]
    public static partial void ClientLogoffRequested(ILogger logger, int sessionId, Cleanup.WtsSessionState state, int win32Error);

    [LoggerMessage(EventId = 1617, EventName = "ClientLogoffCompleted", Level = LogLevel.Information,
        Message = "Logout del cliente completato: {Count} sessioni chiuse.")]
    public static partial void ClientLogoffCompleted(ILogger logger, int count);

    [LoggerMessage(EventId = 1618, EventName = "ClientLogoffTimedOut", Level = LogLevel.Warning,
        Message = "Logout del cliente non completato: {Remaining} sessioni ancora presenti.")]
    public static partial void ClientLogoffTimedOut(ILogger logger, int remaining);

    [LoggerMessage(EventId = 1619, EventName = "ClientProfileAbsent", Level = LogLevel.Information,
        Message = "Nessun profilo registrato per {Sid}: niente da eliminare.")]
    public static partial void ClientProfileAbsent(ILogger logger, string sid);

    [LoggerMessage(EventId = 1620, EventName = "ClientProfileDeleteFailed", Level = LogLevel.Error,
        Message = "Profilo di {Sid} non eliminato ({Reason}, Win32 {Win32Error}).")]
    public static partial void ClientProfileDeleteFailed(ILogger logger, string sid, string reason, int win32Error);

    [LoggerMessage(EventId = 1621, EventName = "ClientProfileDeleted", Level = LogLevel.Information,
        Message = "Profilo di {Sid} eliminato con DeleteProfileW al tentativo {Attempt}.")]
    public static partial void ClientProfileDeleted(ILogger logger, string sid, int attempt);

    [LoggerMessage(EventId = 1622, EventName = "ClientProfileDeleteRetry", Level = LogLevel.Information,
        Message = "Eliminazione del profilo di {Sid}: tentativo {Attempt} non riuscito (Win32 {Win32Error}), nuovo tentativo tra 2 s.")]
    public static partial void ClientProfileDeleteRetry(ILogger logger, string sid, int attempt, int win32Error);

    [LoggerMessage(EventId = 1623, EventName = "ClientProfileFolderDeleteError", Level = LogLevel.Warning,
        Message = "Cartella del profilo di {Sid} rimasta: cancellazione gestita non riuscita ({ExceptionType}, 0x{HResult:X8}).")]
    public static partial void ClientProfileFolderDeleteError(ILogger logger, string sid, string exceptionType, int hResult);

    [LoggerMessage(EventId = 1624, EventName = "ClientProfileRemnants", Level = LogLevel.Warning,
        Message = "Restano parti del profilo di {Sid} dopo l'eliminazione: {Remnant}.")]
    public static partial void ClientProfileRemnants(ILogger logger, string sid, string remnant);

    [LoggerMessage(EventId = 1625, EventName = "LauncherDataInvalid", Level = LogLevel.Error,
        Message = "Pulizia dei file del launcher {Launcher}: voce di configurazione non valida ({Reason}).")]
    public static partial void LauncherDataInvalid(ILogger logger, string launcher, string reason);

    [LoggerMessage(EventId = 1626, EventName = "LauncherDataSkipped", Level = LogLevel.Information,
        Message = "Launcher {Launcher} non installato (cartella assente): voce saltata.")]
    public static partial void LauncherDataSkipped(ILogger logger, string launcher);

    [LoggerMessage(EventId = 1627, EventName = "LauncherDataLinkInPath", Level = LogLevel.Warning,
        Message = "Pulizia del launcher {Launcher}, schema {Pattern}: collegamento nel percorso, non seguito.")]
    public static partial void LauncherDataLinkInPath(ILogger logger, string launcher, string pattern);

    [LoggerMessage(EventId = 1628, EventName = "LauncherDataCleaned", Level = LogLevel.Information,
        Message = "Pulizia del launcher {Launcher}, schema {Pattern}: {Count} elementi cancellati.")]
    public static partial void LauncherDataCleaned(ILogger logger, string launcher, string pattern, int count);

    [LoggerMessage(EventId = 1629, EventName = "LauncherDataCleanFailed", Level = LogLevel.Warning,
        Message = "Pulizia del launcher {Launcher}, schema {Pattern}: non riuscita dopo il nuovo tentativo ({ExceptionType}, 0x{HResult:X8}).")]
    public static partial void LauncherDataCleanFailed(ILogger logger, string launcher, string pattern, string exceptionType, int hResult);

    [LoggerMessage(EventId = 1630, EventName = "FreshSessionTemporaryProfile", Level = LogLevel.Warning,
        Message = "Nuovo accesso del cliente {Sid} con profilo temporaneo (Q117).")]
    public static partial void FreshSessionTemporaryProfile(ILogger logger, string sid);

    [LoggerMessage(EventId = 1631, EventName = "FreshSessionReady", Level = LogLevel.Information,
        Message = "Nuovo accesso del cliente {Sid} con profilo nuovo.")]
    public static partial void FreshSessionReady(ILogger logger, string sid);

    [LoggerMessage(EventId = 1632, EventName = "FreshSessionOldProfile", Level = LogLevel.Information,
        Message = "Sessione del cliente {Sid} con profilo creato prima dell'eliminazione: attesa di un profilo nuovo.")]
    public static partial void FreshSessionOldProfile(ILogger logger, string sid);

    [LoggerMessage(EventId = 1633, EventName = "FreshSessionTimedOut", Level = LogLevel.Warning,
        Message = "Nessun nuovo accesso del cliente con profilo nuovo entro il tempo del passo (sessione attiva presente: {SessionPresent}).")]
    public static partial void FreshSessionTimedOut(ILogger logger, bool sessionPresent);

    [LoggerMessage(EventId = 1634, EventName = "CleanupClientAccountRejected", Level = LogLevel.Error,
        Message = "Passo di pulizia {Step}: account del cliente {Sid} non ammesso ({Reason}); nessuna operazione su sessioni o profilo (client-account-rejected).")]
    public static partial void CleanupClientAccountRejected(ILogger logger, string step, string sid, string reason);

    [LoggerMessage(EventId = 1635, EventName = "ProfileRedirectionCheckSkipped", Level = LogLevel.Warning,
        Message = "Controllo dei reindirizzamenti fuori dal profilo saltato su richiesta del gestore (comando {CommandId}, piano 078): i file del cliente fuori dal profilo non vengono controllati ne' cancellati.")]
    public static partial void ProfileRedirectionCheckSkipped(ILogger logger, Guid commandId);

    [LoggerMessage(EventId = 1636, EventName = "LauncherDataRootLinked", Level = LogLevel.Warning,
        Message = "Pulizia dei file del launcher {Launcher}: la cartella del launcher o un suo antenato (profondita' {Depth}) e' un collegamento, non seguito (launcher-clean-failed).")]
    public static partial void LauncherDataRootLinked(ILogger logger, string launcher, int depth);

    [LoggerMessage(EventId = 1637, EventName = "LauncherDataClientSessionPresent", Level = LogLevel.Warning,
        Message = "Pulizia dei file dei launcher non eseguita: {SessionCount} sessioni del cliente ancora presenti (piano 078, m4; launcher-clean-failed).")]
    public static partial void LauncherDataClientSessionPresent(ILogger logger, int sessionCount);

    // 1650-1699: azioni del cliente (piano 038).
    [LoggerMessage(EventId = 1651, EventName = "ClientActionAccepted", Level = LogLevel.Information,
        Message = "Azione del cliente {Action} accettata.")]
    public static partial void ClientActionAccepted(ILogger logger, string action);

    [LoggerMessage(EventId = 1652, EventName = "ClientActionRejected", Level = LogLevel.Information,
        Message = "Azione del cliente {Action} rifiutata: {ErrorCode}.")]
    public static partial void ClientActionRejected(ILogger logger, string action, string errorCode);

    // 1700-1749: shell e lavori in background (piani 038, 040).
    [LoggerMessage(EventId = 1701, EventName = "ShellNotificationDropped", Level = LogLevel.Debug,
        Message = "Notifica {Type} per la shell scartata: nessuna shell collegata.")]
    public static partial void ShellNotificationDropped(ILogger logger, string type);

    // 1750-1799: sessione del cliente e supervisione della shell (piano 040).
    [LoggerMessage(EventId = 1751, EventName = "ClientSessionChanged", Level = LogLevel.Information,
        Message = "Sessione del cliente: {SessionId} (utente {UserName}).")]
    public static partial void ClientSessionChanged(ILogger logger, int? sessionId, string? userName);

    [LoggerMessage(EventId = 1752, EventName = "ShellSupervisionDisabled", Level = LogLevel.Warning,
        Message = "Agent:Shell:ExecutablePath vuoto: nessuna supervisione della shell.")]
    public static partial void ShellSupervisionDisabled(ILogger logger);

    [LoggerMessage(EventId = 1753, EventName = "ShellStarted", Level = LogLevel.Information,
        Message = "Shell avviata: processo {ProcessId} nella sessione {SessionId}.")]
    public static partial void ShellStarted(ILogger logger, int processId, int sessionId);

    [LoggerMessage(EventId = 1754, EventName = "ShellRestarted", Level = LogLevel.Information,
        Message = "Shell riavviata: processo {ProcessId} nella sessione {SessionId}, {ElapsedMs} ms dopo l'uscita (AG-08: <= 3000).")]
    public static partial void ShellRestarted(ILogger logger, int processId, int sessionId, long elapsedMs);

    [LoggerMessage(EventId = 1755, EventName = "ShellAdopted", Level = LogLevel.Information,
        Message = "Shell gia' in esecuzione adottata: processo {ProcessId} nella sessione {SessionId}.")]
    public static partial void ShellAdopted(ILogger logger, int processId, int sessionId);

    [LoggerMessage(EventId = 1756, EventName = "ShellExited", Level = LogLevel.Warning,
        Message = "Shell uscita (processo {ProcessId}); uscite nella finestra: {RecentExits}.")]
    public static partial void ShellExited(ILogger logger, int processId, int recentExits);

    [LoggerMessage(EventId = 1757, EventName = "ShellCrashLoop", Level = LogLevel.Error,
        Message = "Ciclo di crash della shell: {RecentExits} uscite in {WindowSeconds} s. Avviso shell-crash-loop.")]
    public static partial void ShellCrashLoop(ILogger logger, int recentExits, int windowSeconds);

    [LoggerMessage(EventId = 1758, EventName = "ShellStartFailed", Level = LogLevel.Error,
        Message = "Avvio della shell non riuscito (Win32 {Win32Error}): nuovo tentativo.")]
    public static partial void ShellStartFailed(ILogger logger, int win32Error, Exception exception);

    [LoggerMessage(EventId = 1759, EventName = "ShellSessionEnded", Level = LogLevel.Information,
        Message = "Sessione {SessionId} chiusa o cambiata: la shell {ProcessId} non si riavvia in quella sessione.")]
    public static partial void ShellSessionEnded(ILogger logger, int processId, int sessionId);

    // Piano 054 (Q93): shell non avviata dall'agente terminata e sostituita.
    [LoggerMessage(EventId = 1760, EventName = "ForeignShellTerminated", Level = LogLevel.Warning,
        Message = "Shell {ProcessId} non avviata dall'agente nella sessione {SessionId}: terminata (sorvegliata: {Watched}), parte quella dell'agente.")]
    public static partial void ForeignShellTerminated(ILogger logger, int processId, int sessionId, bool watched);

    // Piano 069, par. 5.2 (Q114): descrittore ristretto della shell disattivato da configurazione.
    [LoggerMessage(EventId = 1761, EventName = "ShellProcessAccessUnrestricted", Level = LogLevel.Warning,
        Message = "Agent:Shell:RestrictProcessAccess = false: la shell nasce senza descrittore ristretto. Avviso shell-unrestricted.")]
    public static partial void ShellProcessAccessUnrestricted(ILogger logger);

    // Piano 069, par. 5.3: shell trovata al primo controllo ma non adottabile (verifica sull'handle fallita), trattata come estranea.
    [LoggerMessage(EventId = 1762, EventName = "ShellAdoptionRejected", Level = LogLevel.Warning,
        Message = "Shell {ProcessId} nella sessione {SessionId} non adottata ({Reason}): trattata come estranea.")]
    public static partial void ShellAdoptionRejected(ILogger logger, int processId, int sessionId, string reason);

    // Piano 070, par. 5.2: shell non avviata perche' il profilo del cliente non e' disponibile (nuovo tentativo).
    [LoggerMessage(EventId = 1763, EventName = "ShellProfileUnavailable", Level = LogLevel.Error,
        Message = "Shell non avviata nella sessione {SessionId}: profilo del cliente non disponibile, nuovo tentativo.")]
    public static partial void ShellProfileUnavailable(ILogger logger, int sessionId);

    [LoggerMessage(EventId = 1764, EventName = "ShellDefaultDaclUnrestricted", Level = LogLevel.Warning,
        Message = "Agent:Shell:RestrictDefaultDacl = false: la shell nasce senza DACL predefinita ristretta, i thread creati dopo l'avvio non sono protetti (ripiego del piano 077, da riattivare).")]
    public static partial void ShellDefaultDaclUnrestricted(ILogger logger);

    [LoggerMessage(EventId = 1702, EventName = "BackgroundWorkFailed", Level = LogLevel.Error,
        Message = "Lavoro in background {Name} terminato con un errore.")]
    public static partial void BackgroundWorkFailed(ILogger logger, string name, Exception exception);

    // 1800-1849: catalogo in cache, immagini, voci installate (piano 039). Mai comandi di avvio nei log.
    [LoggerMessage(EventId = 1801, EventName = "CatalogSynced", Level = LogLevel.Information,
        Message = "Catalogo sincronizzato: versione {CatalogVersion}, {ItemCount} voci, {DiscardedCount} scartate.")]
    public static partial void CatalogSynced(ILogger logger, long catalogVersion, int itemCount, int discardedCount);

    [LoggerMessage(EventId = 1802, EventName = "CatalogSyncFailed", Level = LogLevel.Warning,
        Message = "Sincronizzazione del catalogo non riuscita ({Reason}): resta il catalogo in cache.")]
    public static partial void CatalogSyncFailed(ILogger logger, string reason);

    [LoggerMessage(EventId = 1803, EventName = "CatalogItemWarning", Level = LogLevel.Warning,
        Message = "Voce del catalogo {CatalogItemId}: {Code}.")]
    public static partial void CatalogItemWarning(ILogger logger, string code, Guid catalogItemId);

    [LoggerMessage(EventId = 1811, EventName = "MediaStored", Level = LogLevel.Information,
        Message = "Immagine del catalogo salvata: {FileName} ({Bytes} byte).")]
    public static partial void MediaStored(ILogger logger, string fileName, int bytes);

    [LoggerMessage(EventId = 1812, EventName = "MediaRejected", Level = LogLevel.Warning,
        Message = "Immagine del catalogo scartata ({Reason}): {Sha256}.")]
    public static partial void MediaRejected(ILogger logger, string reason, string sha256);

    [LoggerMessage(EventId = 1813, EventName = "MediaDownloadFailed", Level = LogLevel.Warning,
        Message = "Download dell'immagine {Sha256} non riuscito ({Reason}).")]
    public static partial void MediaDownloadFailed(ILogger logger, string sha256, string reason);

    [LoggerMessage(EventId = 1814, EventName = "MediaDeleted", Level = LogLevel.Information,
        Message = "File non piu' usato rimosso dalla cache delle immagini: {FileName}.")]
    public static partial void MediaDeleted(ILogger logger, string fileName);

    [LoggerMessage(EventId = 1815, EventName = "MediaDeleteFailed", Level = LogLevel.Warning,
        Message = "Impossibile rimuovere {FileName} dalla cache delle immagini ({Reason}).")]
    public static partial void MediaDeleteFailed(ILogger logger, string fileName, string reason);

    [LoggerMessage(EventId = 1816, EventName = "ClientUserMissing", Level = LogLevel.Warning,
        Message = "Utente cliente {UserName} non trovato: la cartella delle immagini resta senza il permesso di lettura del cliente.")]
    public static partial void ClientUserMissing(ILogger logger, string userName);

    [LoggerMessage(EventId = 1817, EventName = "MediaEntrySkipped", Level = LogLevel.Warning,
        Message = "Elemento della cache delle immagini {Name} ignorato: non e' un file regolare (cartella o collegamento), non si cancella ne' si segue.")]
    public static partial void MediaEntrySkipped(ILogger logger, string name);

    [LoggerMessage(EventId = 1821, EventName = "InstalledNotVerifiable", Level = LogLevel.Debug,
        Message = "Voce {CatalogItemId}: solo nomi di file, installata = {IsInstalled} in base al launcher (non verificabile).")]
    public static partial void InstalledNotVerifiable(ILogger logger, Guid catalogItemId, bool isInstalled);

    [LoggerMessage(EventId = 1822, EventName = "InstalledReported", Level = LogLevel.Information,
        Message = "Voci installate inviate al server: {Installed} su {Total}.")]
    public static partial void InstalledReported(ILogger logger, int total, int installed);

    [LoggerMessage(EventId = 1823, EventName = "InstalledReportFailed", Level = LogLevel.Warning,
        Message = "Invio delle voci installate non riuscito ({Reason}): si ritenta al prossimo collegamento.")]
    public static partial void InstalledReportFailed(ILogger logger, string reason);

    [LoggerMessage(EventId = 1824, EventName = "InstalledScanFailed", Level = LogLevel.Warning,
        Message = "Controllo delle voci installate non riuscito ({Reason}).")]
    public static partial void InstalledScanFailed(ILogger logger, string reason);

    // 1850-1899: named pipe della shell (piano 041). Mai il contenuto dei messaggi, solo tipo e motivo.
    [LoggerMessage(EventId = 1851, EventName = "PipeListening", Level = LogLevel.Information,
        Message = "Pipe della shell {PipeName} in ascolto.")]
    public static partial void PipeListening(ILogger logger, string pipeName);

    [LoggerMessage(EventId = 1852, EventName = "PipeSquatted", Level = LogLevel.Error,
        Message = "La pipe {PipeName} esiste gia' (creata da un altro processo, {Reason}): nuovo tentativo tra {RetrySeconds} s.")]
    public static partial void PipeSquatted(ILogger logger, string pipeName, string reason, int retrySeconds);

    [LoggerMessage(EventId = 1853, EventName = "PipeClientRejected", Level = LogLevel.Warning,
        Message = "Connessione alla pipe rifiutata: processo {ProcessId}, motivo {Reason}.")]
    public static partial void PipeClientRejected(ILogger logger, int? processId, string reason);

    [LoggerMessage(EventId = 1854, EventName = "PipeClientSidMissing", Level = LogLevel.Warning,
        Message = "SID dell'utente cliente {UserName} non trovato: la pipe della shell non viene creata.")]
    public static partial void PipeClientSidMissing(ILogger logger, string userName);

    [LoggerMessage(EventId = 1855, EventName = "ShellConnected", Level = LogLevel.Information,
        Message = "Shell collegata alla pipe (versione {ShellVersion}).")]
    public static partial void ShellConnected(ILogger logger, string shellVersion);

    [LoggerMessage(EventId = 1856, EventName = "ShellDisconnected", Level = LogLevel.Information,
        Message = "Shell scollegata dalla pipe: {Reason}.")]
    public static partial void ShellDisconnected(ILogger logger, Pipes.ShellDisconnectReason reason);

    [LoggerMessage(EventId = 1857, EventName = "ShellHelloRejected", Level = LogLevel.Warning,
        Message = "Stretta di mano della shell rifiutata: {Reason}.")]
    public static partial void ShellHelloRejected(ILogger logger, string reason);

    [LoggerMessage(EventId = 1858, EventName = "ShellMessageDiscarded", Level = LogLevel.Warning,
        Message = "Messaggio della shell scartato ({Reason}); scarti nell'ultimo minuto: {RecentDiscards}.")]
    public static partial void ShellMessageDiscarded(ILogger logger, string reason, int recentDiscards);

    [LoggerMessage(EventId = 1859, EventName = "ShellMessageTooLarge", Level = LogLevel.Error,
        Message = "Messaggio per la shell di {Bytes} byte oltre il massimo della pipe: non inviato.")]
    public static partial void ShellMessageTooLarge(ILogger logger, int bytes);

    [LoggerMessage(EventId = 1860, EventName = "ShellCloseWindowsDone", Level = LogLevel.Information,
        Message = "La shell ha segnalato la chiusura di {WindowsSignalled} finestre (operazione {OperationId}).")]
    public static partial void ShellCloseWindowsDone(ILogger logger, Guid operationId, int windowsSignalled);

    // Piano 054: la shell sorvegliata e' cambiata con un client collegato.
    [LoggerMessage(EventId = 1861, EventName = "PipeClientSuperseded", Level = LogLevel.Information,
        Message = "Connessione della shell {ProcessId} chiusa: la shell sorvegliata ora e' {SupervisedProcessId}.")]
    public static partial void PipeClientSuperseded(ILogger logger, int processId, int? supervisedProcessId);

    // 1900-1949: avvio delle voci e riconoscimento dei processi (piano 044). Mai righe di comando complete nei log.
    [LoggerMessage(EventId = 1901, EventName = "LaunchRejected", Level = LogLevel.Information,
        Message = "Avvio della voce {CatalogItemId} rifiutato: {ErrorCode}.")]
    public static partial void LaunchRejected(ILogger logger, Guid catalogItemId, string errorCode);

    [LoggerMessage(EventId = 1902, EventName = "LaunchStarted", Level = LogLevel.Information,
        Message = "Voce {CatalogItemId} ({Kind}) avviata come utente cliente: processo {ProcessId} ({Executable}).")]
    public static partial void LaunchStarted(ILogger logger, Guid catalogItemId, CatalogItemKind kind, int processId, string executable);

    [LoggerMessage(EventId = 1903, EventName = "LaunchCommandInvalid", Level = LogLevel.Warning,
        Message = "Comando della voce {CatalogItemId} non avviabile ({Failure}, schema {Scheme}).")]
    public static partial void LaunchCommandInvalid(ILogger logger, Guid catalogItemId, Launching.LaunchResolveFailure failure, string? scheme);

    [LoggerMessage(EventId = 1904, EventName = "LaunchStartFailed", Level = LogLevel.Error,
        Message = "Avvio della voce {CatalogItemId} non riuscito (Win32 {Win32Error}).")]
    public static partial void LaunchStartFailed(ILogger logger, Guid catalogItemId, int win32Error, Exception exception);

    // Piano 054 e 070: solo il numero delle variabili scartate (e di quelle con valore non sicuro), mai nomi ne' valori.
    [LoggerMessage(EventId = 1905, EventName = "ChildEnvironmentFiltered", Level = LogLevel.Debug,
        Message = "Ambiente del processo del cliente filtrato: {DiscardedCount} variabili dell'utente scartate, {UnsafeCount} per valore non sicuro.")]
    public static partial void ChildEnvironmentFiltered(ILogger logger, int discardedCount, int unsafeCount);

    // Piano 070, par. 5.1: profilo registrato non valido. Solo SID e motivo, mai percorsi.
    [LoggerMessage(EventId = 1906, EventName = "ClientProfileRejected", Level = LogLevel.Warning,
        Message = "Profilo registrato del SID {Sid} non valido: {Reason}.")]
    public static partial void ClientProfileRejected(ILogger logger, string sid, string reason);

    // Piano 070, par. 5.2: avvio come cliente rifiutato senza profilo valido (o con un profilo temporaneo).
    [LoggerMessage(EventId = 1907, EventName = "ClientProfileUnavailable", Level = LogLevel.Warning,
        Message = "Avvio nella sessione {SessionId} rifiutato: profilo del cliente non disponibile ({Reason}).")]
    public static partial void ClientProfileUnavailable(ILogger logger, int sessionId, string reason);

    [LoggerMessage(EventId = 1908, EventName = "LaunchProfileUnavailable", Level = LogLevel.Warning,
        Message = "Avvio della voce {CatalogItemId} non riuscito: profile-unavailable.")]
    public static partial void LaunchProfileUnavailable(ILogger logger, Guid catalogItemId);

    // Piano 070, par. 5.2: nomi ricavati dal profilo presenti in Agent:ChildEnvironment:UserVariables (accettati e ignorati).
    [LoggerMessage(EventId = 1909, EventName = "ProfileDerivedVariablesConfigured", Level = LogLevel.Information,
        Message = "{Count} variabili di Agent:ChildEnvironment:UserVariables sono ricavate dal profilo: il valore dell'utente si ignora.")]
    public static partial void ProfileDerivedVariablesConfigured(ILogger logger, int count);

    [LoggerMessage(EventId = 1911, EventName = "GameDetected", Level = LogLevel.Information,
        Message = "Gioco {CatalogItemId} in esecuzione ({ProcessName}): evento {EventType}.")]
    public static partial void GameDetected(ILogger logger, Guid catalogItemId, string processName, AgentEventType eventType);

    [LoggerMessage(EventId = 1912, EventName = "GameStopped", Level = LogLevel.Information,
        Message = "Gioco {CatalogItemId} chiuso ({ProcessName}).")]
    public static partial void GameStopped(ILogger logger, Guid catalogItemId, string processName);

    [LoggerMessage(EventId = 1913, EventName = "GameOutsideSession", Level = LogLevel.Warning,
        Message = "Gioco {CatalogItemId} ({ProcessName}) in esecuzione nello stato {State}: pulizia incompleta?")]
    public static partial void GameOutsideSession(ILogger logger, Guid catalogItemId, string processName, StationState state);

    [LoggerMessage(EventId = 1914, EventName = "ProcessPathDenied", Level = LogLevel.Debug,
        Message = "Percorso del processo {ProcessId} ({ImageName}) non leggibile: vale solo il nome del file.")]
    public static partial void ProcessPathDenied(ILogger logger, int processId, string imageName);

    [LoggerMessage(EventId = 1915, EventName = "FirstGameStateFailed", Level = LogLevel.Warning,
        Message = "Primo gioco della sessione {SessionId}: stato locale non portato in InGame (stato {State}).")]
    public static partial void FirstGameStateFailed(ILogger logger, Guid sessionId, StationState state);

    [LoggerMessage(EventId = 1916, EventName = "ProcessScanFailed", Level = LogLevel.Warning,
        Message = "Giro del monitor dei processi non riuscito ({Kind}).")]
    public static partial void ProcessScanFailed(ILogger logger, string kind, Exception exception);

    // 1950-1979: chiusura delle applicazioni e spegnimento (piano 045). Mai righe di comando o dati del cliente.
    [LoggerMessage(EventId = 1951, EventName = "AppCloseStarted", Level = LogLevel.Information,
        Message = "Chiusura delle applicazioni del cliente ({Scope}): {Count} processi.")]
    public static partial void AppCloseStarted(ILogger logger, string scope, int count);

    [LoggerMessage(EventId = 1952, EventName = "AppCloseShellUnavailable", Level = LogLevel.Information,
        Message = "Shell non collegata: nessun WM_CLOSE, si attende e poi si terminano i processi rimasti.")]
    public static partial void AppCloseShellUnavailable(ILogger logger);

    [LoggerMessage(EventId = 1953, EventName = "AppCloseShellAckTimeout", Level = LogLevel.Warning,
        Message = "La shell non ha confermato closeWindows {OperationId} entro {Seconds} s.")]
    public static partial void AppCloseShellAckTimeout(ILogger logger, Guid operationId, int seconds);

    [LoggerMessage(EventId = 1954, EventName = "ProcessTerminated", Level = LogLevel.Information,
        Message = "Processo {ProcessId} ({ImageName}) ancora attivo dopo {GraceSeconds} s: terminato.")]
    public static partial void ProcessTerminated(ILogger logger, int processId, string imageName, int graceSeconds);

    [LoggerMessage(EventId = 1955, EventName = "ProcessTerminateFailed", Level = LogLevel.Warning,
        Message = "Processo {ProcessId} ({ImageName}) non terminato: {Outcome} (Win32 {Win32Error}).")]
    public static partial void ProcessTerminateFailed(ILogger logger, int processId, string imageName, Closing.ProcessTerminateOutcome outcome, int win32Error);

    [LoggerMessage(EventId = 1956, EventName = "AppCloseCompleted", Level = LogLevel.Information,
        Message = "Chiusura ({Scope}) completata: {Count} processi, {ClosedByWindow} usciti dopo WM_CLOSE.")]
    public static partial void AppCloseCompleted(ILogger logger, string scope, int count, int closedByWindow);

    [LoggerMessage(EventId = 1957, EventName = "AppCloseIncomplete", Level = LogLevel.Warning,
        Message = "Chiusura ({Scope}) incompleta: {Remaining} processi su {Count} ancora in esecuzione.")]
    public static partial void AppCloseIncomplete(ILogger logger, string scope, int count, int remaining);

    [LoggerMessage(EventId = 1958, EventName = "AppCloseRejected", Level = LogLevel.Information,
        Message = "Chiusura della voce {CatalogItemId} rifiutata: {ErrorCode}.")]
    public static partial void AppCloseRejected(ILogger logger, Guid catalogItemId, string errorCode);

    [LoggerMessage(EventId = 1961, EventName = "PowerSimulated", Level = LogLevel.Warning,
        Message = "{Action}: spegnimento simulato (SessionMode = CurrentUser), nessuna chiamata a InitiateShutdown.")]
    public static partial void PowerSimulated(ILogger logger, string action);

    [LoggerMessage(EventId = 1962, EventName = "PowerInitiated", Level = LogLevel.Information,
        Message = "{Action} di Windows avviato tra {DelaySeconds} s.")]
    public static partial void PowerInitiated(ILogger logger, string action, int delaySeconds);

    [LoggerMessage(EventId = 1963, EventName = "PowerFailed", Level = LogLevel.Error,
        Message = "{Action} di Windows non riuscito (Win32 {Win32Error}): stato locale ripristinato.")]
    public static partial void PowerFailed(ILogger logger, string action, int win32Error);

    [LoggerMessage(EventId = 1964, EventName = "PowerAppsStillRunning", Level = LogLevel.Warning,
        Message = "{Action}: {Remaining} processi del cliente non chiusi; Windows li chiudera' con lo spegnimento.")]
    public static partial void PowerAppsStillRunning(ILogger logger, string action, int remaining);
}
