namespace Underdome.Server.Agents;

/// <summary>Messaggi di log degli agenti (EventId 1050-1069). Solo numeri di postazione, IP, MAC e versioni:
/// mai token, codici di registrazione o intestazioni <c>Authorization</c> (SC-13, regola 5 di CLAUDE.md).</summary>
internal static partial class AgentsLog
{
    [LoggerMessage(EventId = 1050, EventName = "AgentEnrolled", Level = LogLevel.Information,
        Message = "Postazione {StationNumber} registrata da {RemoteIp} (MAC {MacAddress}, agente {AgentVersion}) (SC-13).")]
    public static partial void AgentEnrolled(ILogger logger, int stationNumber, string? remoteIp, string macAddress, string agentVersion);

    [LoggerMessage(EventId = 1051, EventName = "AgentEnrollFailed", Level = LogLevel.Warning,
        Message = "Registrazione rifiutata da {RemoteIp}: codice errato o scaduto (SC-13).")]
    public static partial void AgentEnrollFailed(ILogger logger, string? remoteIp);

    [LoggerMessage(EventId = 1052, EventName = "AgentConnected", Level = LogLevel.Information,
        Message = "Agente della postazione {StationNumber} collegato da {RemoteIp}.")]
    public static partial void AgentConnected(ILogger logger, int stationNumber, string? remoteIp);

    [LoggerMessage(EventId = 1053, EventName = "AgentConnectionReplaced", Level = LogLevel.Warning,
        Message = "Nuova connessione della postazione {StationNumber} da {RemoteIp}: la precedente (da {PreviousIp}) viene chiusa (Q23).")]
    public static partial void AgentConnectionReplaced(ILogger logger, int stationNumber, string? remoteIp, string? previousIp);

    [LoggerMessage(EventId = 1054, EventName = "AgentDisconnected", Level = LogLevel.Information,
        Message = "Agente della postazione {StationNumber} scollegato.")]
    public static partial void AgentDisconnected(ILogger logger, int stationNumber);

    [LoggerMessage(EventId = 1055, EventName = "AgentHelloAccepted", Level = LogLevel.Information,
        Message = "Hello della postazione {StationNumber}: agente {AgentVersion}, stato locale {LocalState}, MAC {MacAddress}.")]
    public static partial void HelloAccepted(ILogger logger, int stationNumber, string agentVersion, Underdome.Contracts.Stations.StationState localState, string macAddress);

    [LoggerMessage(EventId = 1056, EventName = "AgentUnsupportedProtocol", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: protocollo {ProtocolVersion} non supportato (atteso {Expected}); connessione chiusa.")]
    public static partial void UnsupportedProtocol(ILogger logger, int stationNumber, int protocolVersion, int expected);

    [LoggerMessage(EventId = 1057, EventName = "StationMacChanged", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: MAC cambiato da {OldMac} a {NewMac} (WL-01).")]
    public static partial void MacChanged(ILogger logger, int stationNumber, string oldMac, string newMac);

    [LoggerMessage(EventId = 1058, EventName = "StationOffline", Level = LogLevel.Information,
        Message = "Postazione {StationNumber} offline ({Reason}); avviso creato: {AlertRaised} (PN-05).")]
    public static partial void StationOffline(ILogger logger, int stationNumber, string reason, bool alertRaised);

    [LoggerMessage(EventId = 1059, EventName = "AgentTokenNoLongerValid", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: token revocato, sostituito o postazione disabilitata; connessione chiusa (SC-13).")]
    public static partial void TokenNoLongerValid(ILogger logger, int stationNumber);

    [LoggerMessage(EventId = 1060, EventName = "StationStateMismatch", Level = LogLevel.Debug,
        Message = "Postazione {StationNumber}: stato dichiarato {AgentState}, stato del server {ServerState} (il server e' l'autorita').")]
    public static partial void StateMismatch(ILogger logger, int stationNumber, Underdome.Contracts.Stations.StationState agentState, Underdome.Contracts.Stations.StationState serverState);

    [LoggerMessage(EventId = 1061, EventName = "EnrollmentCodeCreated", Level = LogLevel.Information,
        Message = "Codice di registrazione generato per la postazione {StationNumber}, valido fino a {ExpiresAt} (il codice non si registra).")]
    public static partial void EnrollmentCodeCreated(ILogger logger, int stationNumber, DateTimeOffset expiresAt);

    [LoggerMessage(EventId = 1062, EventName = "AgentTokenRevoked", Level = LogLevel.Warning,
        Message = "Token della postazione {StationNumber} revocato.")]
    public static partial void TokenRevoked(ILogger logger, int stationNumber);

    [LoggerMessage(EventId = 1063, EventName = "PresenceMonitorFailed", Level = LogLevel.Error,
        Message = "Errore del controllo della presenza delle postazioni.")]
    public static partial void PresenceMonitorFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1064, EventName = "TokenRevalidationFailed", Level = LogLevel.Error,
        Message = "Errore della rivalidazione dei token delle connessioni.")]
    public static partial void RevalidationFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1065, EventName = "AgentMessageRejected", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: messaggio {Method} rifiutato ({Error}).")]
    public static partial void MessageRejected(ILogger logger, int stationNumber, string method, string error);

    [LoggerMessage(EventId = 1066, EventName = "AgentConfigNotificationFailed", Level = LogLevel.Warning,
        Message = "Invio di ConfigChanged alla postazione {StationId} non riuscito.")]
    public static partial void ConfigNotificationFailed(ILogger logger, Guid stationId, Exception exception);

    // EventId 1350-1370: ricezione eventi, segnalazioni e riconciliazione (piano 013).
    [LoggerMessage(EventId = 1350, EventName = "AgentEventBatchTooLarge", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: lotto di {Count} eventi oltre il limite di {MaxEventsPerBatch} (SC-13).")]
    public static partial void EventBatchTooLarge(ILogger logger, int stationNumber, int count, int maxEventsPerBatch);

    [LoggerMessage(EventId = 1351, EventName = "AgentEventSequenceGap", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: buco nella numerazione degli eventi (ricevuta {ReceivedSequence}, attesa {ExpectedSequence}) (TR-04).")]
    public static partial void EventSequenceGap(ILogger logger, int stationNumber, long receivedSequence, long expectedSequence);

    [LoggerMessage(EventId = 1352, EventName = "AgentEventRejected", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: evento {EventId} (seq {Sequence}, tipo {EventType}) rifiutato ({Reason}) (AG-04).")]
    public static partial void EventRejected(
        ILogger logger,
        int stationNumber,
        Guid eventId,
        long sequence,
        Underdome.Contracts.Agents.AgentEventType eventType,
        Underdome.Contracts.Agents.EventRejectionReason reason);

    [LoggerMessage(EventId = 1353, EventName = "AgentEventClockSkew", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: evento {EventId} (seq {Sequence}) oltre la tolleranza oraria ({OccurredAt} vs {ServerTime}) (SC-13).")]
    public static partial void EventClockSkew(
        ILogger logger,
        int stationNumber,
        Guid eventId,
        long sequence,
        DateTimeOffset occurredAt,
        DateTimeOffset serverTime);

    [LoggerMessage(EventId = 1354, EventName = "AgentCleanupFailed", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: pulizia fallita con codice {ErrorCode}; stato Bloccata e avviso creato (SC-10).")]
    public static partial void CleanupFailed(ILogger logger, int stationNumber, string errorCode);

    [LoggerMessage(EventId = 1355, EventName = "AgentSessionGapDetected", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: buco nella sessione {SessionId} da {From} a {To} (TR-06).")]
    public static partial void SessionGapDetected(
        ILogger logger,
        int stationNumber,
        Guid sessionId,
        DateTimeOffset from,
        DateTimeOffset to);

    [LoggerMessage(EventId = 1356, EventName = "AgentLateEventApplied", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: evento tardivo {EventType} ({EventId}) applicato alla sessione chiusa {SessionId} ({OccurredAt} <= {ClosedAt}) (TR-04).")]
    public static partial void LateEventApplied(
        ILogger logger,
        int stationNumber,
        Guid sessionId,
        Guid eventId,
        Underdome.Contracts.Agents.AgentEventType eventType,
        DateTimeOffset occurredAt,
        DateTimeOffset closedAt);

    [LoggerMessage(EventId = 1357, EventName = "AgentEventAfterClose", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: evento {EventType} ({EventId}) ricevuto dopo la chiusura della sessione {SessionId} ({OccurredAt} > {ClosedAt}) (TR-04).")]
    public static partial void EventAfterClose(
        ILogger logger,
        int stationNumber,
        Guid sessionId,
        Guid eventId,
        Underdome.Contracts.Agents.AgentEventType eventType,
        DateTimeOffset occurredAt,
        DateTimeOffset? closedAt);

    [LoggerMessage(EventId = 1358, EventName = "AgentAlertRecorded", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: segnalazione {AlertType} ({AlertId}, codice {Code}) registrata (PN-05).")]
    public static partial void AlertRecorded(
        ILogger logger,
        int stationNumber,
        Underdome.Contracts.Agents.AgentAlertType alertType,
        Guid alertId,
        string? code);

    [LoggerMessage(EventId = 1359, EventName = "AgentSequenceAhead", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: LastAckedSequence dell'agente ({LastAckedSequence}) supera ServerLastSequence ({ServerLastSequence}) (possibile ripristino da backup) (NF-04).")]
    public static partial void AgentSequenceAhead(ILogger logger, int stationNumber, long lastAckedSequence, long serverLastSequence);

    [LoggerMessage(EventId = 1360, EventName = "AgentEventConcurrencyConflict", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: conflitto di concorrenza durante l'applicazione dell'evento seq {Sequence} (TR-04).")]
    public static partial void EventConcurrencyConflict(ILogger logger, int stationNumber, long sequence);

    [LoggerMessage(EventId = 1361, EventName = "AgentEventConstraintViolation", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: vincolo di integrita' violato durante l'applicazione dell'evento seq {Sequence} (TR-04).")]
    public static partial void EventConstraintViolation(ILogger logger, int stationNumber, long sequence, Exception exception);

    [LoggerMessage(EventId = 1362, EventName = "AgentAlertRateLimited", Level = LogLevel.Warning,
        Message = "Postazione {StationId}: limite di {PermitLimit} segnalazioni in {WindowSeconds} s superato (SC-13).")]
    public static partial void AlertRateLimited(ILogger logger, Guid stationId, int permitLimit, int windowSeconds);

    [LoggerMessage(EventId = 1363, EventName = "AgentAlertOccurredAtNormalized", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: OccurredAt {RawOccurredAt} dell'avviso {AlertId} fuori tolleranza; normalizzato all'ora del server {ServerTime} (SC-13).")]
    public static partial void AlertOccurredAtNormalized(ILogger logger, int stationNumber, Guid alertId, DateTimeOffset rawOccurredAt, DateTimeOffset serverTime);

    [LoggerMessage(EventId = 1364, EventName = "CleanupStartedWhileBlocked", Level = LogLevel.Warning,
        Message = "Postazione {StationNumber}: CleanupStarted (evento {EventId}, seq {Sequence}) ricevuto con la postazione Bloccata senza un \"Riprova pulizia\" del gestore da collegare (motivo {Reason}); nessuna transizione (SC-10, D-22).")]
    public static partial void CleanupStartedWhileBlocked(ILogger logger, int stationNumber, Guid eventId, long sequence, string reason);

    [LoggerMessage(EventId = 1365, EventName = "StationProfileExcludedDevicesInvalid", Level = LogLevel.Warning,
        Message = "Profilo {ProfileId}: elenco dei dispositivi esclusi non valido o oltre i limiti ({Reason}); voci non valide scartate (FE-07, NF-04).")]
    public static partial void StationProfileExcludedDevicesInvalid(ILogger logger, Guid profileId, string reason);
}
