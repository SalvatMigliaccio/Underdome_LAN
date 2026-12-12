namespace Underdome.Server.Panel.Hubs;

/// <summary>Messaggi di log per l'hub e le notifiche del pannello (EventId 1420-1439).
/// Mai PIN, token, cookie o segreti nei log (regola 5 di CLAUDE.md).</summary>
internal static partial class PanelLog
{
    [LoggerMessage(EventId = 1420, EventName = "PanelConnected", Level = LogLevel.Information,
        Message = "Operatore {OperatorId} connesso all'hub /hubs/panel (connessione {ConnectionId}).")]
    public static partial void PanelConnected(ILogger logger, Guid operatorId, string connectionId);

    [LoggerMessage(EventId = 1421, EventName = "PanelDisconnected", Level = LogLevel.Information,
        Message = "Operatore {OperatorId} disconnesso dall'hub /hubs/panel (connessione {ConnectionId}).")]
    public static partial void PanelDisconnected(ILogger logger, Guid operatorId, string connectionId);

    [LoggerMessage(EventId = 1422, EventName = "PanelNotificationFailed", Level = LogLevel.Warning,
        Message = "Invio della notifica {EventName} ai client del pannello non riuscito.")]
    public static partial void NotificationFailed(ILogger logger, string eventName, Exception exception);

    [LoggerMessage(EventId = 1423, EventName = "PanelConnectionRevoked", Level = LogLevel.Information,
        Message = "Connessione /hubs/panel {ConnectionId} dell'operatore {OperatorId} chiusa: {Reason} (SC-14).")]
    public static partial void ConnectionRevoked(ILogger logger, Guid operatorId, string connectionId, string reason);

    [LoggerMessage(EventId = 1424, EventName = "PanelRevalidationFailed", Level = LogLevel.Warning,
        Message = "Errore durante la rivalidazione periodica delle connessioni /hubs/panel.")]
    public static partial void RevalidationFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1425, EventName = "SessionHourlyMonitorFailed", Level = LogLevel.Error,
        Message = "Errore durante il controllo periodico degli avvisi orari di sessione (PN-05).")]
    public static partial void SessionHourlyMonitorFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1426, EventName = "SessionHourlyAlertRaised", Level = LogLevel.Information,
        Message = "Postazione {StationNumber}: avviso orario (ora {HourIndex}) creato per la sessione {SessionId} (PN-05).")]
    public static partial void SessionHourlyAlertRaised(ILogger logger, int stationNumber, int hourIndex, Guid sessionId);

    [LoggerMessage(EventId = 1427, EventName = "PanelStaticRootMissing", Level = LogLevel.Information,
        Message = "Cartella statica del pannello non trovata ({Path}); serving della SPA non attivo.")]
    public static partial void StaticRootMissing(ILogger logger, string path);

    [LoggerMessage(EventId = 1428, EventName = "PanelStaticRootReady", Level = LogLevel.Information,
        Message = "Serving della SPA del pannello attivo dalla cartella {Path}.")]
    public static partial void StaticRootReady(ILogger logger, string path);
}
