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
}
